"""Build a new LakeSyncRadio folder from a local music collection."""

import argparse
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import subprocess
import tempfile


def convert(pair):
    number, source = pair
    target = staging / f'track{number}.ogg'
    seconds = float(subprocess.check_output([
        'ffprobe', '-v', 'error', '-show_entries', 'format=duration', '-of', 'csv=p=0', source]))
    rate = min(144, int(45 * 1024 * 1024 * 8 / seconds / 1000))
    subprocess.run([
        'ffmpeg', '-nostdin', '-v', 'error', '-xerror', '-i', source, '-map', '0:a:0',
        '-map_metadata', '-1', '-map_chapters', '-1', '-ac', '2', '-ar', '44100',
        '-c:a', 'libvorbis', '-b:a', f'{rate}k', target], check=True)
    if not 0 < target.stat().st_size <= 48 * 1024 * 1024:
        raise ValueError(f'{source} exceeds the LakeSync song size limit')
    return f'{target.name}\t{source.stem}\n'


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('source', type=Path)
    parser.add_argument('game', type=Path)
    args = parser.parse_args()
    output = args.game / 'LakeSyncRadio'
    if output.exists():
        parser.error(f'Move {output} aside before rebuilding.')
    formats = {'.webm', '.mkv', '.mp3', '.ogg', '.flac', '.wav', '.m4a', '.mp4', '.opus'}
    tracks = sorted((p for p in args.source.iterdir() if p.is_file() and p.suffix.lower() in formats),
                    key=lambda p: p.name.casefold())
    if not 1 <= len(tracks) <= 200:
        parser.error(f'Expected 1-200 tracks, found {len(tracks)}.')
    with tempfile.TemporaryDirectory(dir=args.game) as tmp:
        staging = Path(tmp) / output.name
        staging.mkdir()
        with ThreadPoolExecutor(max_workers=6) as pool:
            listing = ''.join(pool.map(convert, enumerate(tracks, 1)))
        (staging / 'playlist.tsv').write_text(listing, encoding='utf-8')
        staging.rename(output)
    print(f'{len(tracks)} songs ready in {output}')
