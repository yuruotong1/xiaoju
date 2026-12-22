from pathlib import Path
from macholib.MachO import MachO
from macholib.util import in_system_path
from PyInstaller.utils import osx
import PyInstaller.__main__
def thin(filename,thin_arch,output_filename=None):
    binary=MachO(filename)
    archs=osx.get_binary_architectures(filename)[1]
    h=binary.headers[archs.index(thin_arch)]
    data=Path(filename).read_bytes()[h.offset:h.offset+h.size]
    Path(output_filename or filename).write_bytes(data)
def rewrite(filename,target_rpath):
    binary=MachO(filename)
    def convert(path):
        if in_system_path(path): return None
        return target_rpath+'/'+Path(path).name
    if binary.rewriteLoadCommands(convert):
        with open(filename,'r+b') as f: binary.write(f)
osx.convert_binary_to_thin_arch=thin
osx.set_dylib_dependency_paths=rewrite
PyInstaller.__main__.run()
