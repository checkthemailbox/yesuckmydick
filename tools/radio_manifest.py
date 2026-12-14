import hashlib
from pathlib import Path
import re
import subprocess
import sys

folder = Path(sys.argv[1])
rows = []
for line in (folder / 'playlist.tsv').read_text(encoding='utf-8').splitlines():
    name, title = line.split('\t', 1)
    assert name == f'track{len(rows)+1}.ogg'
    path = folder / name
    duration = subprocess.check_output(['ffprobe', '-v', 'error', '-show_entries',
                                        'format=duration', '-of', 'csv=p=0', path])
    title = re.sub(r' \[[\w-]{11}\]$', '', title)
    digest = hashlib.sha256(path.read_bytes()).hexdigest()
    rows.append(f'{name}\t{round(float(duration)*1000)}\t{digest}\t{title}\n')
assert 0 < len(rows) <= 200
(Path(__file__).resolve().parents[1] / 'data/radio.tsv').write_text(''.join(rows), encoding='utf-8')
