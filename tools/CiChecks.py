"""Offline PR policy checks. Never print candidate secrets or PR-controlled Markdown."""
import json
import os
from pathlib import Path
import re
import subprocess
import sys
sys.dont_write_bytecode = True

from importlib.util import module_from_spec, spec_from_file_location


def git(*args):
    return subprocess.check_output(['git', *args]).decode().strip('\0').split('\0')


def regions():
    root = Path('code/BigBlueFish.Windows/assets/regions')
    def read(name):
        return json.loads((root / (name+'.json')).read_text('utf-8-sig'))
    china = read('china-regions')
    for code, name in [('71', '台湾省'), ('81', '香港特别行政区'), ('82', '澳门特别行政区')]:
        if [r['Name'] for r in china if r['Code'] == code and r['Level'] == 0 and r['ParentCode'] == '0'] != [name]:
            raise ValueError('Check China region '+code)
    for item in read('world-countries') + read('world-regions'):
        if any(re.match(r'^(TW|HK|MO|TWN|HKG|MAC)(?:$|[.-])', item.get(k,''), re.I) for k in ('Code','ParentCode')):
            raise ValueError('Check country and region hierarchy')
        if 'EnglishName' in item and re.search('台湾|臺灣|香港|澳门|澳門|Taiwan|Hong Kong|Macao|Macau', item['Name']+item['EnglishName'], re.I):
            raise ValueError('Unexpected separate country entry')


def inspect(files):
    forbidden = re.compile(r'(^|/)(preferences\.json(\.bak)?|\.env|id_rsa|id_ed25519|[^/]+\.(gguf|pfx|key|log))$', re.I)
    pattern = re.compile(rb'-----BEGIN (?:RSA |EC |OPENSSH )?PRIVATE KEY-----|\b(?:gh[pousr]_[A-Za-z0-9]{36,}|github_pat_[A-Za-z0-9_]{60,}|sk-[a-zA-Z0-9_-]{32,})\b')
    for name in files:
        p = Path(name)
        if forbidden.search(name):
            raise ValueError('Unexpected runtime or credential file: '+ascii(name))
        if not p.is_file() or p.is_symlink():
            continue
        with p.open('rb') as stream:
            if b'\x00' in stream.read(8192):
                continue
            stream.seek(0)
            for line, data in enumerate(stream, 1):
                if pattern.search(data):
                    raise ValueError(f'Possible secret: {ascii(name)} line {line}')


def main():
    base = os.getenv('BASE_SHA', '')
    all_files = set(git('ls-files','-z'))
    full = not base or not base.strip('0')
    files = all_files if full else set(git('diff','--no-renames','--name-only','-z',base,'HEAD')) - {''}
    regions()
    inspect(all_files)
    patch = '' if full else subprocess.check_output(['git','diff','--no-renames','-U0',base,'HEAD','--','*.cs','*.csproj','*.ps1','*.py','*.sh',':!tools/CiChecks.py']).decode(errors='replace')
    added = '\n'.join(line[1:] for line in patch.splitlines() if line.startswith('+') and not line.startswith('+++'))
    def matches(pattern):
        return any(re.search(pattern, f, re.I) for f in files)
    rules = {
        '对外文档': matches(r'^(README.md|CHANGELOG.md|LICENSE|release/|\.github/CONTRIBUTING.md)'),
        '依赖或锁文件': matches(r'lock.json$') or bool(re.search(r'<PackageReference\s', added)),
        'macOS 专属文件，需要安排真机验证': matches(r'BigBlueFish.Mac/|macos'),
        '工作流、测试或审查规则': matches(r'^(.github/workflows/|.githooks/|code/tests/|tools/(Check|Verify|Ci))'),
        '项目版本': 'Version.props' in files,
        '可能涉及人设或提示词': matches('persona|prompt|brief|skill') or bool(re.search('人设|提示词|systemPrompt', added, re.I)),
        '可能新增网络请求': bool(re.search('https?://|HttpClient|SendAsync|Invoke-WebRequest', added, re.I)),
        '程序修改未同步功能规格': matches(r'\.cs$') and not matches(r'^docs/specs/'),
        '较大改动，请核对范围及体积': len(files)>40 or sum(Path(f).stat().st_size for f in files if Path(f).is_file() and not Path(f).is_symlink()) > 25000000,
    }
    summary = ['### 蓝色大肥鱼 · 需要维护者留意的改动', f'涉及 {len(files)} 个文件。']
    summary.extend('- '+label for label, value in rules.items() if value)
    if 'GITHUB_STEP_SUMMARY' in os.environ:
        with open(os.environ['GITHUB_STEP_SUMMARY'],'a',encoding='utf8') as report:
            print(*summary,sep='\n',file=report)
    print(*summary,sep='\n')
    build = full or matches(r'^(code/|tools/|deployment/|installer/|uninstaller/|\.github/workflows/)|\.(props|targets|csproj)$')
    mac = build and (full or matches(r'^(code/(?!tests/)|tools/|deployment/|\.github/workflows/)|\.(props|targets|csproj)$'))
    if 'GITHUB_OUTPUT' in os.environ:
        with open(os.environ['GITHUB_OUTPUT'],'a') as out:
            print('build='+str(build).lower(), 'mac='+str(mac).lower(), sep='\n',file=out)
    spec = spec_from_file_location('media', Path(__file__).with_name('Verify-AnimationMedia.py'))
    media = module_from_spec(spec)
    spec.loader.exec_module(media)
    media.ROOT = Path.cwd()
    media.FISH = media.ROOT / 'code/BigBlueFish.Windows/assets/fish'
    media.main(None if full or 'tools/Verify-AnimationMedia.py' in files else files)


if __name__ == '__main__':
    main()
