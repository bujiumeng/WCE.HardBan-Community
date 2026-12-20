"""无网络。用 C# 原始源码和小型测试替身运行规则。目标需要 .NET 8 或更新的 SDK。"""
import os, re, subprocess, sys, tempfile, pathlib, shutil
Path=pathlib.Path
ROOT=Path(__file__).resolve().parents[1]
TEST=ROOT/'tests'
SRC=ROOT/'src'
def load(name,src=SRC):
    return (src/(name+'.cs')).read_text(encoding='utf-8-sig')
def block(txt,marker):
    a=txt.index(marker); b=txt.index('{',a)
    level=0
    for i in range(b,len(txt)):
        if txt[i]=='{':level+=1
        if txt[i]=='}':
            level-=1
            if level==0:return txt[a:i+1]
    raise ValueError(marker)
def portion(s,a,b):
    i=s.index(a)
    return s[i:s.index(b,i+len(a))]
def run(name,files,legacy=False,json_ref=False):
    sdk=Path(os.environ.get('TEST_DOTNET') or shutil.which('dotnet') or 'dotnet')
    env={**os.environ,'DOTNET_CLI_TELEMETRY_OPTOUT':'1','DOTNET_NOLOGO':'1','DOTNET_GENERATE_ASPNET_CERTIFICATE':'false','DOTNET_CLI_UI_LANGUAGE':'en-US'}
    if sdk.is_absolute():env['DOTNET_ROOT']=str(sdk.parent)
    with tempfile.TemporaryDirectory(prefix='HB_'+name+'_',dir=ROOT) as tmp:
        base=Path(tmp)
        (base/'NuGet.Config').write_text('<configuration><packageSources><clear/></packageSources></configuration>')
        define='LEGACY' if legacy else 'CURRENT'
        reference=""
        if json_ref:
            shutil.copy2(ROOT/'refs'/'Newtonsoft.Json.dll',base)
            reference='<ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>Newtonsoft.Json.dll</HintPath></Reference></ItemGroup>' 
        (base/'test.csproj').write_text(f'''<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net{env.get('TEST_TFM','8.0')}</TargetFramework>
    <OutputType>Exe</OutputType>
    <DefineConstants>{define}</DefineConstants>
    <NoWarn>CS0649;CS0414;CS0169</NoWarn>
  </PropertyGroup>
  {reference}
</Project>''')
        for key,code in files.items(): (base/(key+'.cs')).write_text(code,encoding='utf-8')
        env["HB_ROOT"]=str(ROOT)
        subprocess.run([str(sdk),'run' ,'-c','Release','--project','test.csproj','-v:q'],cwd=base,env=env,check=True)
if __name__=='__main__':
    for script in sorted(TEST.glob("test_*.py")):
        print(f"== {script.stem} ==",flush=True)
        subprocess.run([sys.executable,'-X','utf8',str(script)],check=True)
