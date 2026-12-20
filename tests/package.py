"""Validate the source manifest and create local archives. Nothing is published."""
from pathlib import Path, PurePosixPath
from hashlib import sha256
import argparse
import json
import os
import re
import tempfile
import xml.etree.ElementTree as ET
import zipfile

root = Path(__file__).resolve().parents[1]
base = 'WCE.HardBan-Community'
meta = json.loads((root/'mod.json').read_text('utf-8-sig'))
version = meta['version']
manifest = root/'SOURCE.sha256'
if not re.fullmatch(r'\d+\.\d+\.\d+',version) or meta['id'] != 'wce.hardban':
    raise ValueError('模组名称或版本不匹配')
if ET.parse(root/'WceHardBan.csproj').findtext('.//Version') != version:
    raise ValueError('工程版本不匹配')

def digest(p):
    return sha256(p.read_bytes()).hexdigest()

def files_for_source():
    names = ['.gitattributes','.gitignore','LICENSE','README.md','Build.ps1','mod.json',
             'NuGet.Config','WceHardBan.csproj','deployment/README.md',
             'deployment/Services.example.cs','workshop/description.txt','workshop/changenote.txt',
             'workshop/force-update.txt','workshop/community.json']
    for sub,types in (('src',{'.cs'}),('tests',{'.cs','.ps1','.py'})):
        for p in (root/sub).iterdir():
            if p.suffix.lower() in types and not p.name.lower().endswith('.local.cs'):
                names.append(p.relative_to(root).as_posix())
    output={}
    for name in sorted(names):
        f=root/name
        if (PurePosixPath(name).is_absolute() or '..' in PurePosixPath(name).parts or
            f.is_symlink() or not f.is_file() or not f.resolve().is_relative_to(root) or
            '\n' in name or '\r' in name or name in output):
            raise ValueError('文件缺失或路径无效 '+name)
        output[name]=f
    return output

def manifest_body(files):
    return ''.join(digest(p)+'  '+name+'\n' for name,p in sorted(files.items()))

def archive(files,kind,folder):
    out=root/'deliverables'
    out.mkdir(exist_ok=True)
    dest=out/f'{base}-{version}-{kind}.zip'
    with tempfile.NamedTemporaryFile(delete=False,dir=out,suffix='.tmp') as current:
        temp=Path(current.name)
    try:
        with zipfile.ZipFile(temp,'w',compression=zipfile.ZIP_DEFLATED,compresslevel=9) as z:
            for name,p in sorted(files.items()):
                info=zipfile.ZipInfo(folder+'/'+name,(2026,12,20,0,0,0))
                info.create_system=3
                info.external_attr=0o100644 << 16
                z.writestr(info,p.read_bytes(),compress_type=zipfile.ZIP_DEFLATED,compresslevel=9)
        with zipfile.ZipFile(temp) as z:
            if z.testzip() is not None or len(z.namelist())!=len(files):
                raise ValueError('压缩文件校验失败')
            for name,p in files.items():
                if z.read(folder+'/'+name)!=p.read_bytes():
                    raise ValueError('压缩内容不符 '+name)
        os.replace(temp,dest)
    finally:
        temp.unlink(missing_ok=True)
    print(kind,len(files),'files',digest(dest),dest.name)

def package_source():
    files=files_for_source()
    if manifest.is_symlink() or manifest.read_bytes()!=manifest_body(files).encode('utf-8'):
        raise ValueError('源码与清单不一致。修改后请审查变更，再用 --refresh-manifest 更新清单。')
    files['SOURCE.sha256']=manifest
    archive(files,'source',base)

def package_workshop(force):
    dll=root/'build'/'WCE.HardBan.dll'
    if not dll.is_file() or dll.is_symlink() or not dll.resolve().is_relative_to(root):
        raise ValueError('请先运行 Build.ps1 编译本地版本')
    files={'WCE.HardBan.dll':dll,'mod.json':root/'mod.json','LICENSE':root/'LICENSE'}
    if force:
        flag=root/'workshop'/'force-update.txt'
        if flag.read_text(encoding='utf-8-sig').strip()!=version:
            raise ValueError('强制更新标记与项目版本不一致')
        files['force-update.txt']=flag
    archive(files,'workshop-forced' if force else 'workshop','WCE.HardBan')

if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('--source',action='store_true',help='核验并打包开源项目，不包含部署配置和依赖')
    parser.add_argument('--workshop',action='store_true',help='打包最近一次编译结果、模组清单和许可证')
    parser.add_argument('--force-update',action='store_true',help='明确选择后才加入工坊强制更新标志')
    parser.add_argument('--refresh-manifest',action='store_true',help='维护者审核变更后重建源码摘要清单')
    opt=parser.parse_args()
    if opt.force_update and not opt.workshop:parser.error('--force-update 需要同时传入 --workshop')
    if opt.refresh_manifest:
        if manifest.is_symlink():raise ValueError('清单不能是符号链接')
        manifest.write_bytes(manifest_body(files_for_source()).encode('utf-8'))
        print('SOURCE.sha256 updated')
    if opt.source or not (opt.workshop or opt.refresh_manifest):package_source()
    if opt.workshop:package_workshop(opt.force_update)
