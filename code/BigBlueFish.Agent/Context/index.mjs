// Loaded only in the pet's own ACP process, never in the user's profile.
export const name = 'fish-context';
export const inject = ['llm'];
export function apply(ctx, { contextWindow }) {
  if (!Number.isSafeInteger(contextWindow) || contextWindow <= 0) return;
  ctx.provide('fishContext', { contextWindow });
  const llm = ctx.llm;
  const keys = ['resolveModelInfo', 'prepareCall'];
  if (!keys.every(key => typeof llm[key] === 'function')) return;
  for (const key of keys) {
    const original = llm[key];
    const descriptor = Object.getOwnPropertyDescriptor(llm, key);
    const capped = async function (...args) {
      const result = await original.apply(this, args);
      const actual = result?.context?.contextWindow;
      if (!Number.isFinite(actual) || actual <= contextWindow) return result;
      const context = Object.freeze({ ...result.context, contextWindow });
      return Object.freeze({ ...result, context });
    };
    Object.defineProperty(llm, key, { configurable: true, writable: true, value: capped });
    ctx.on('dispose', () => {
      if (llm[key] !== capped) return;
      if (descriptor) Object.defineProperty(llm, key, descriptor);
      else delete llm[key];
    });
  }
}
