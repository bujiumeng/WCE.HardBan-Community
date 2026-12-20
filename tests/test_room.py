from harness import *
files={n:load(n) for n in ['RoomNameText','RoomPresets','MapRefresh','ClassBellPermission']}
rp=files['RoomPresets']
files['RoomPresets']=rp.replace(block(rp,'static string FindPresetFile('),'static string FindPresetFile()=>FilePath;')
nm=load("RoomNameFeature")
files['Name']='namespace WceHardBan { static class RoomNameFeature { internal const int MaxNameChars = 48;'+block(nm,'internal static string Clamp(')+block(nm,'internal static string BuildPublishedName(')+'}}'
files['Simulation']=load('RoomCases',TEST)
run('room',files,json_ref=True)
