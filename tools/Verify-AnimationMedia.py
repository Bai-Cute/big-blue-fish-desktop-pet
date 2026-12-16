"""Check both outfits and decode changed VP9 frames, including the alpha plane."""
import json
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
FISH = ROOT / 'code/BigBlueFish.Windows/assets/fish'
# Remove entries as the four reviewed placeholders are replaced.
PENDING = {name + '.webm' for name in ('点击回应-挠痒咯咯笑', '整体换装试色', '悠闲哼歌', '原地重力下蹲压缩')}


def verify(path, compat):
    width, height, rate = (640, 360, 24) if compat else (1280, 720, 60)
    data = subprocess.check_output(['ffprobe', '-v', 'error', '-show_streams', '-of', 'json', str(path)], timeout=30)
    streams = json.loads(data)['streams']
    if len(streams) != 1 or tuple(streams[0][k] for k in ('codec_name', 'width', 'height', 'r_frame_rate')) != ('vp9', width, height, f'{rate}/1'):
        raise ValueError(f'{path}: unexpected video format')
    # Full decode with fatal errors, sample alpha at 2s. The native decoder loses alpha.
    data = subprocess.check_output(['ffmpeg', '-v', 'error', '-xerror', '-nostdin', '-threads', '2',
        '-c:v', 'libvpx-vp9', '-i', str(path), '-vf', f'select=eq(n\\,{rate*2}),alphaextract',
        '-fps_mode', 'passthrough', '-pix_fmt', 'gray', '-f', 'rawvideo', 'pipe:1'], timeout=120)
    if len(data) != width * height or min(data) != 0 or max(data) < 200:
        raise ValueError(f'{path}: alpha or duration invalid')


def main(changed):
    rules = json.loads((FISH / 'animations.json').read_text('utf-8-sig'))
    files = {r['File'] for r in rules}
    ids = {r['Id'] for r in rules}
    if len(files) != len(ids) or len(ids) != len(rules) or len(ids) != 106:
        raise ValueError('Expected 106 unique actions and filenames')
    for name in ('winter.png', 'regular.png'):
        if not (FISH / name).read_bytes().startswith(b'\x89PNG\r\n\x1a\n'):
            raise ValueError(name)
    work = []
    for outfit in ('', 'winter'):
        expected = files - PENDING if outfit else files
        if '待机呼吸休闲.webm' not in expected or not PENDING <= files:
            raise ValueError('Invalid placeholder list or idle fallback')
        for variant in ('', 'compat'):
            directory = FISH / outfit / variant
            found = {p.name for p in directory.glob('*.webm')}
            if expected != found:
                raise ValueError(f'{directory}: {expected ^ found}')
            for name in sorted(found):
                p = directory / name
                if p.is_symlink() or not p.stat().st_size:
                    raise ValueError(p)
                if changed is None or p.relative_to(ROOT).as_posix() in changed:
                    work.append((p, bool(variant)))
    from concurrent.futures import ThreadPoolExecutor
    with ThreadPoolExecutor(max_workers=2) as pool:
        list(pool.map(lambda args: verify(*args), work))
    checked = len(work)
    print(f'Both catalogs complete. Decoded {checked} clips.')


if __name__ == '__main__':
    main(None if len(sys.argv) == 1 else set(sys.argv[1:]))
