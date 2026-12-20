from harness import *
mods=['LocalFile','LoadOrderGuard','HardBanApi','Announce','Sw','VictimGuard']
run('settings',{**{n:load(n) for n in mods},'Cases':load('SettingsCases',TEST)},json_ref=True)
