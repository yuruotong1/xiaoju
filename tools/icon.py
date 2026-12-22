"""Unpack the original Xiaoju artwork into native iconutil inputs."""
from pathlib import Path
from struct import unpack_from

ico=Path('src/Orange.ico').read_bytes()
folder=Path('build/Orange.iconset')
folder.mkdir(exist_ok=True,parents=True)
for i in range(unpack_from('<H',ico,4)[0]):
    w=ico[6+i*16] or 256
    size,offset=unpack_from('<II',ico,14+16*i)
    data=ico[offset:offset+size]
    if not data.startswith(b'\x89PNG'): continue
    for n,scale in [(w,1),(w//2,2)]:
        if n not in (16,32,128,256,512): continue
        suffix='@2x' if scale==2 else ''
        (folder/f'icon_{n}x{n}{suffix}.png').write_bytes(data)
Path('src/orange.png').write_bytes((folder/'icon_256x256.png').read_bytes())
