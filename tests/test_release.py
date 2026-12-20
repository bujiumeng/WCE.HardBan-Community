from harness import *
u=load('UpdateCheck')
release=load('ReleaseFiles')
assert 'Assembly.Load(' not in release and 'Process.Start(' not in u and 'SubscribeItem(' not in u
parts='''using System;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
namespace WceHardBan {
static class Shared { public const string OwnerSteamId = "test-author"; }
static partial class TestRelease {
'''+re.search(r'internal static readonly ulong WorkshopId = .*?;',u).group()+'\n'.join(block(u,x) for x in ('static string ParseDescription(','static string ParseVersion(','static bool IsSevere(','internal static int Compare(','static int[] Split('))+'}}'
run('release',{'ReleaseFiles':release,'CommunityServices':load('CommunityServices'),'TestServices':load('TestServices',TEST),'Extract':parts,'Cases':load('ReleaseCases',TEST)},json_ref=True)
