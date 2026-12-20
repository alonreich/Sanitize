using System.Runtime.InteropServices;

namespace Sanitization.TestGate;

public static unsafe partial class TestAudio
{
    private static readonly Guid ClsidEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    private static readonly Guid IidSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
    private static readonly Guid IidSessionControl2 = new("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D");
    private static readonly Guid IidSimpleVolume = new("87CE5498-68D6-44E5-9215-6DA47EF883D8");
    private static readonly Guid Context = new("3E1F5B0A-6C2D-4E8B-9A1F-7D4C2B8E6A10");

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint reserved, uint coInit);

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(Guid* clsid, nint outer, uint context, Guid* iid, nint* result);

    private static nint Slot(nint obj, int index) => (*(nint**)obj)[index];

    private static void Release(nint obj)
    {
        if (obj != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(obj, 2))(obj);
    }

    private static nint Query(nint obj, Guid iid)
    {
        nint result = 0;
        return ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(obj, 0))(obj, &iid, &result) == 0 ? result : 0;
    }

    public static void InitThread() => CoInitializeEx(0, 0);

    public static int Apply(ICollection<uint> pids, int volume, bool muted)
    {
        if (pids.Count == 0) return 0;
        var level = Math.Clamp(volume, 0, 100) / 100f;
        var changed = 0;
        nint enumerator = 0, devices = 0;
        var clsid = ClsidEnumerator;
        var iid = IidEnumerator;
        try
        {
            if (CoCreateInstance(&clsid, 0, 0x17, &iid, &enumerator) != 0 || enumerator == 0) return 0;
            if (((delegate* unmanaged[Stdcall]<nint, int, uint, nint*, int>)Slot(enumerator, 3))(enumerator, 0, 1, &devices) != 0) return 0;
            uint count = 0;
            ((delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(devices, 3))(devices, &count);
            for (uint d = 0; d < count; d++)
            {
                nint device = 0, manager = 0, sessions = 0;
                try
                {
                    if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(devices, 4))(devices, d, &device) != 0) continue;
                    var managerIid = IidSessionManager2;
                    if (((delegate* unmanaged[Stdcall]<nint, Guid*, uint, nint, nint*, int>)Slot(device, 3))(device, &managerIid, 0x17, 0, &manager) != 0) continue;
                    if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(manager, 5))(manager, &sessions) != 0) continue;
                    var total = 0;
                    ((delegate* unmanaged[Stdcall]<nint, int*, int>)Slot(sessions, 3))(sessions, &total);
                    for (var i = 0; i < total; i++)
                    {
                        nint control = 0, control2 = 0, simple = 0;
                        try
                        {
                            if (((delegate* unmanaged[Stdcall]<nint, int, nint*, int>)Slot(sessions, 4))(sessions, i, &control) != 0) continue;
                            control2 = Query(control, IidSessionControl2);
                            if (control2 == 0) continue;
                            uint pid = 0;
                            ((delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(control2, 14))(control2, &pid);
                            if (!pids.Contains(pid)) continue;
                            simple = Query(control, IidSimpleVolume);
                            if (simple == 0) continue;
                            var ctx = Context;
                            ((delegate* unmanaged[Stdcall]<nint, float, Guid*, int>)Slot(simple, 3))(simple, level, &ctx);
                            ((delegate* unmanaged[Stdcall]<nint, int, Guid*, int>)Slot(simple, 5))(simple, muted ? 1 : 0, &ctx);
                            changed++;
                        }
                        finally { Release(simple); Release(control2); Release(control); }
                    }
                }
                finally { Release(sessions); Release(manager); Release(device); }
            }
        }
        finally { Release(devices); Release(enumerator); }
        return changed;
    }
}
