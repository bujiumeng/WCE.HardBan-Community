from harness import *
s=load('FlowGuard')
parts=portion(s,'internal static int SelfReleases','internal static void Install()')+block(s,'static bool BeforeRelease(')+block(s,'static bool IsManualRescueClose(')+block(s,'internal static void Forget(')+block(s,'internal static void ResetSession(')
obs=load('SyncObserverGuard')
hooks=portion(obs,'static MethodInfo _applySnapshot;', 'static void ObserveSeat(')+block(obs,'static bool Prefix(')
fixture=load('RescueCases',TEST).replace('/* REAL FLOW */',parts).replace('/* REAL SEAT */',hooks)
run('rescue',{'Cases':fixture,'Seats':load('SyncSanitizer'),'Relay':load('SeatRelay')})
