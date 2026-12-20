param([Parameter(Mandatory=$true)][string]$GameDir)
$ErrorActionPreference='Stop'
$dir=Join-Path $GameDir 'Worst Class Ever_Data\Managed'
$root=Split-Path $PSScriptRoot
$lib=Join-Path $dir 'Mono.Cecil.dll'
if(-not ('Mono.Cecil.AssemblyDefinition' -as [type])){Add-Type -LiteralPath $lib}
$game=[Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $dir 'Assembly-CSharp.dll'))
$plugin=[Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $root 'build\WCE.HardBan.dll'))
try {
    # Validate the first call of the compiled entry points without starting Unity or networking.
    $gates=@(
        'Shared get_ReadOn CanRead','Shared get_ReportOn CanReport',
        'Shared Tick CanRead','Shared ForcePull CanRead',
        'Shared Report ReportOn','Shared FlushPending ReportOn',
        'UpdateCheck Tick CanUpdate','UpdateCheck Begin CanUpdate','UpdateCheck Nudge CanUpdate',
        'UpdateCheck Retry CanUpdate','UpdateCheck ParseDescription CanUpdate',
        'UpdateCheck TryApply CanUpdate','UpdateCheck SteamKick CanUpdate',
        'UpdateNotice Boot CanNotify','UpdateNotice Tick CanNotify','UpdateNotice get_OwnerKnown CanNotify',
        'UpdateNotice Pull CanNotify','UpdateNotice Push CanNotify',
        'ProxyRoute Tick CanProbe','ProxyRoute Probe CanProbe','ProxyRoute Alive CanProbe'
    )
    foreach($gate in $gates){
        $className,$methodName,$property=$gate.Split(' ')
        $targetType=$plugin.MainModule.GetType('WceHardBan.'+$className)
        $targetMethod=@($targetType.Methods|Where-Object Name -eq $methodName)
        if($targetMethod.Count -ne 1 -or !$targetMethod[0].HasBody){throw "Missing entry point $className.$methodName"}
        $call=$targetMethod[0].Body.Instructions |Where-Object {$_.OpCode.Name -in 'call','callvirt'}|Select-Object -First 1
        $guardType=if($property -eq 'ReportOn'){'WceHardBan.Shared'}else{'WceHardBan.CommunityServices'}
        if(!$call -or $call.Operand.Name -ne ('get_'+$property) -or $call.Operand.DeclaringType.FullName -ne $guardType){
            throw "Unexpected first call in $className.$methodName"
        }
    }
    Write-Output "Compiled service checks OK. $($gates.Count) entry points."
    $types=@{}
    foreach($t in $game.MainModule.Types){$types[$t.FullName]=$t}
    $detector=$plugin.MainModule.GetType('WceHardBan.Detect')
    $lines=Get-Content -LiteralPath (Join-Path $root 'src\Detect.cs') -Encoding utf8
    $n=0
    foreach($line in $lines){
        if($line -notmatch '^\s*Patch(?:Post2?)?\(typeof\((\w+)\), "(\w+)", "(\w+)"\)'){continue}
        $name=$Matches[1];$native=$Matches[2];$fix=$Matches[3]
        $handler=@($detector.Methods | Where-Object Name -eq $fix)
        if($handler.Count -ne 1){throw "Missing plug-in hook $fix"}
        $sig=($handler[0].Parameters |ForEach-Object {$_.ParameterType.FullName.TrimEnd('&')}) -join ','
        $found=$false
        foreach($method in $types[$name].Methods){
            if($method.Name -ne $native -or !$method.HasBody){continue}
            $args2=($method.Parameters |ForEach-Object {$_.ParameterType.FullName}) -join ','
            if($args2 -eq $sig){$found=$true;break}
        }
        if(!$found){throw "Game signature mismatch at $name.$native -> $fix"}
        $n++
    }
    if($n -lt 39){throw 'Incomplete hook list'}
    $peel=if($types.ContainsKey("ThrowablePeelFoodComponent")){"ThrowablePeelFoodComponent"}else{"BananaComponent"}
    $armor=0
    foreach($line in (Get-Content -LiteralPath (Join-Path $root 'src\Armor.cs') -Encoding utf8)){
        if($line -notmatch '^\s*Patch\((?:typeof\((\w+)\)|PeelType), "(\w+)"'){continue}
        $name=$Matches[1];$methodName=$Matches[2]
        if(!$name){$name=$peel}
        $matchesInGame=@($types[$name].Methods | Where-Object {$_.Name -eq $methodName -and $_.HasBody})
        if(!$matchesInGame.Count){throw "Missing method $name.$methodName"}
        $armor++
    }
    if($armor -lt 17){throw 'Incomplete armor hook list'}
    function Confirm-GameCallOrder([string]$TypeName,[string]$MethodName,[string]$First,[string]$Second) {
        $m=@($types[$TypeName].Methods|Where-Object Name -eq $MethodName)
        if($m.Count -ne 1){throw "Method not unique $TypeName.$MethodName"}
        $calls=[string[]]@($m[0].Body.Instructions|Where-Object {$_.OpCode.Name -match '^call'}|ForEach-Object {$_.Operand.Name})
        $i=[Array]::IndexOf($calls,$First)
        $j=[Array]::IndexOf($calls,$Second)
        if($i -lt 0 -or $j -le $i){throw "Review order of $First and $Second in $TypeName.$MethodName"}
    }
    Confirm-GameCallOrder 'PhoneComponent' 'OnItemUseSuccess' 'ReduceItemDurability' 'PlayOneShot'
    Confirm-GameCallOrder 'HotPotIngredientComponent' 'Apply' 'ClearHandItem' 'PlayFinishedEatingAudio'
    Confirm-GameCallOrder 'FoodComponent' 'OnItemUseSuccess' 'PlayOneShot' 'ReduceItemDurability'
    Confirm-GameCallOrder 'StudentNPCManager' 'SpawnStudentNpc' 'CreateUnitNetData' 'BroadcastToAllExceptHost'
    Confirm-GameCallOrder 'StudentNPCManager' 'SpawnStudentNpc' 'BroadcastToAllExceptHost' 'CreateCommonUnit'
    Confirm-GameCallOrder 'UnitMessageHandler' 'OnUnitStateMessageRequest' 'BroadcastToAllExcept' 'OnUnitStateMessageResponse'
    Confirm-GameCallOrder 'UnitMessageHandler' 'OnSyncTransformRequest' 'RememberServerBody' 'BroadcastPlayerPose'
    $expectFields=@(
        'Room.mLastJoinId=System.UInt32','StudentNPCManager.isCreating=System.Boolean',
        'StudentNPCManager.npcEntries=System.Collections.Generic.List`1<StudentNPCManager/NPCEntry>',
        'SyncTransformComponet.mServerPoseOrder=SyncTransformComponet/PoseOrder',
        'SyncTransformComponet.mLastServerBody=System.Nullable`1<SyncTransform_S2C>',
        'LeaveRoom_C2S.UID=System.UInt64','TeacherSlashEnd_C2S.eraserTargetUIDs=System.UInt64[]'
    )
    foreach($decl in $expectFields){
        $fieldName,$typeName=$decl -split '=',2
        $owner,$key=$fieldName -split '\.',2
        $field=@($types[$owner].Fields|Where-Object Name -eq $key)
        if($field.Count -ne 1 -or $field[0].FieldType.FullName -ne $typeName){throw "Field mismatch at $decl"}
    }
    $pose=$types['SyncTransformComponet'].NestedTypes | Where-Object Name -eq 'PoseOrder'
    if(-not ($pose.Fields | Where-Object Name -eq 'mAwaitingAnchor')){throw 'Missing native pose state'}
    $expectMethods=@(
        'UnitStateStudentSit.OnActive=System.Int32,FSMChangeStateParam','UnitStateStudentSit.OnExit=System.Int32',
        'SyncTransformComponet.ApplyTransformImmediately=UnityEngine.Vector3,UnityEngine.Vector3',
        'SyncTransformComponet.ApplySnapshotImmediately=UnityEngine.Vector3,UnityEngine.Vector3',
        'SyncTransformComponet.SendCatchupPose=Mirror.NetworkConnectionToClient',
        'UnitManager.GetMountedUnits=System.UInt64',
        'TableConfig.GetExamPaperUnit=',
        'StudentCrawlComponent.get_IsCrawling=',
        'InputManager.SendMsg=eCmdType,eClickType,System.Single',
        'RoomMessageHandler.OnJoinRoomRequest=Mirror.NetworkConnectionToClient,JoinRoom_C2S',
        'RoomMessageHandler.OnLeaveRoomRequest=Mirror.NetworkConnectionToClient,LeaveRoom_C2S',
        'NetManager.OnServerError=Mirror.NetworkConnectionToClient,Mirror.TransportError,System.String',
        'NetManager.OnServerDisconnect=Mirror.NetworkConnectionToClient'
    )
    foreach($decl in $expectMethods){
        $methodName,$sigExpected=$decl -split '=',2
        $owner,$key=$methodName -split '\.',2
        $matched=$false
        foreach($m in $types[$owner].Methods){
            if($m.Name -ne $key -or !$m.HasBody){continue}
            $sigFound=($m.Parameters | ForEach-Object {$_.ParameterType.FullName}) -join ','
            if($sigExpected -eq $sigFound){$matched=$true;break}
        }
        if(!$matched){throw "Method mismatch at $decl"}
    }
    $mounted=@($types['UnitManager'].Methods | Where-Object Name -eq 'GetMountedUnits')
    if($mounted.Count -ne 1 -or $mounted[0].IsStatic -or $mounted[0].ReturnType.FullName -ne 'System.Collections.Generic.IReadOnlyList`1<Unit>'){
        throw 'Mounted item index changed'
    }
    $seatState=@($types['EUnitFsmStateType'].Fields|Where-Object Name -eq 'StudentSit')
    if($seatState.Count -ne 1 -or $seatState[0].Constant -ne 100){throw "Seat state changed"}
    Write-Output "Classroom API OK. Fields $($expectFields.Count+1), methods $($expectMethods.Count), seat state 100, NPC and seat call orders, mounted item index."
    Write-Output "Current game API OK. Detection signatures $n, armor declarations $armor, audio call sequences 3. Peel component $peel."
}finally{
    $plugin.Dispose()
    $game.Dispose()
}
