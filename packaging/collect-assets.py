import pathlib
import shutil
import sys

source = pathlib.Path(sys.argv[1])
target = pathlib.Path(sys.argv[2])
version = sys.argv[3]
target.mkdir()
for path in source.rglob('*'):
    if not path.is_file() or path.name.startswith('assets.'):
        continue
    if path.suffix == '.nupkg' and f'-{version}-' not in path.name:
        continue
    destination = target / path.name
    if destination.exists():
        raise RuntimeError(f'File duplicato tra piattaforme: {path.name}')
    shutil.copy2(path, destination)
