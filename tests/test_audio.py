from harness import *
legacy=len(sys.argv)>1
src=Path(sys.argv[1]) if legacy else SRC
p=load('SoundPolicy',src)
d=load('Detect',src)
audios=sorted(set(re.findall(r'AudioEvents\.(\w+)',p)))
assert len(audios)>=26
code='''
using System;
using System.Collections.Generic;
using UnityEngine;
namespace WceHardBan {
enum AudioEvents { LocalOnly, '''+','.join(audios)+''' }
internal static partial class Detect
{
''' + '\n'.join((
    block(d,'sealed class Win '),
    re.search(r'static readonly Dictionary<ulong, Win> _sound = .*?;',d).group(),
    re.search(r'const int SoundPerSec = .*?;',d).group(),
    block(d,'static bool WindowKey('),
    block(d,'static bool Rate('),
    portion(d,'static readonly Dictionary<string, Win> _soundName','static string MuteName('),
    '' if legacy else block(d,'static void BeforeHotPot('),
    block(d,'static bool BeforePlaySound(')
))+'\n}}\n'
run('audio',{'SoundPolicy':p,'DetectExtract':code,'Simulation':load('AudioCases',TEST)},legacy)
