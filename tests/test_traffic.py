from harness import *
src=load('PacketGuard')
logic=portion(src,'        const int UnknownLimit', '        static AccessTools.FieldRef')+''.join(
    block(src,x) for x in [
        'static bool Dropped(', 'static bool Prefix(', 'static bool OnTransportDataPrefix(',
        'internal static void ForgetConnection(', 'internal static void ResetSession('
    ])
cases=load('TrafficCases',TEST).replace('/* SOURCE */',logic)
run('traffic',{'Cases':cases,'Window':load('ReceiveWindow'),'Integrity':load('MessageIntegrity')})
