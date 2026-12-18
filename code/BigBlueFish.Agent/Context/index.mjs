// Private control channel for this ACP process. Never change model metadata or request limits.
import { createServer } from 'node:net';
import { createInterface } from 'node:readline';
export const name = 'fish-context';
export function apply(ctx) {
  ctx.provide('fishContext', {});
  const endpoint = process.env.BIGBLUEFISH_COMPACT_PIPE;
  delete process.env.BIGBLUEFISH_COMPACT_PIPE;
  if (!endpoint) return;
  const server = createServer(socket => {
    const controller = new AbortController();
    socket.on('error', () => socket.destroy());
    socket.on('close', () => controller.abort());
    const lines = createInterface({ input: socket });
    lines.on('error', () => socket.destroy());
    lines.once('line', async line => {
      const send = data => socket.end(JSON.stringify(data) + '\n');
      try {
        const { sessionId, compact } = JSON.parse(line);
        const agent = ctx.get('agents')?.list().find(a => a.session.id === sessionId);
        const meter = ctx.get('tokenMeter');
        const service = ctx.get('compaction');
        if (!agent || !meter || typeof service?.compactNow !== 'function')
          return send({ state: 'unsupported' });
        if (agent.status !== 'idle') return send({ state: 'busy' });
        const count = () => meter.measure(agent.session).totalTokens;
        const used = count();
        if (!compact || used !== compact) return send({ state: 'measured', used });
        const timeout = AbortSignal.timeout(105000);
        const result = await service.compactNow(agent, AbortSignal.any([controller.signal, timeout]));
        send({ state: result == null ? 'unchanged' : 'completed', used: count() });
      } catch { send({ state: 'failed' }); }
    });
  });
  server.on('error', () => server.close());
  server.listen(endpoint).unref();
  ctx.on('dispose', () => server.close());
}
