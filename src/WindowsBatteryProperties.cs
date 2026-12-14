using System.Runtime.InteropServices;

internal static class WindowsBatteryProperties
{
    internal sealed record Reading(Guid Container, int Level);

    // Bluetooth audio reports battery on the Windows Hands-Free AG PnP node.
    private static readonly PropertyKey Battery = new(new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), 2);
    private static readonly PropertyKey Container = new(new Guid("8C7ED206-3F8A-4827-8841-E23B3D12D096"), 2);
    private const uint PresentEnumerator = 0x101;

    internal static Reading[] Read()
    {
        var readings = new List<Reading>();
        foreach (string bus in new[] { "BTHLE", "BTHENUM" })
        {
            if (CM_Get_Device_ID_List_SizeW(out uint length, bus, PresentEnumerator) != 0 || length < 2) continue;
            var list = new char[length];
            if (CM_Get_Device_ID_ListW(bus, list, length, PresentEnumerator) != 0) continue;
            foreach (string instance in new string(list).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                if (CM_Locate_DevNodeW(out uint node, instance, 0) != 0) continue;
                byte[]? value = ReadProperty(node, Battery, 1, expectedType: 3);
                if (value is not { Length: 1 } || value[0] > 100) continue;
                byte[]? container = ReadProperty(node, Container, 16, expectedType: 13);
                if (container is { Length: 16 }) readings.Add(new Reading(new Guid(container), value[0]));
            }
        }
        return readings.ToArray();
    }

    private static byte[]? ReadProperty(uint node, PropertyKey key, int capacity, uint expectedType)
    {
        var data = new byte[capacity];
        uint length = (uint)capacity;
        if (CM_Get_DevNode_PropertyW(node, ref key, out uint type, data, ref length, 0) != 0 ||
            type != expectedType || length > data.Length) return null;
        return data[..(int)length];
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct PropertyKey(Guid Format, uint Id);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_ID_List_SizeW(out uint length, string filter, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_ID_ListW(string filter, [Out] char[] buffer, uint length, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Locate_DevNodeW(out uint node, string instance, uint flags);
    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern uint CM_Get_DevNode_PropertyW(uint node, ref PropertyKey key, out uint type, [Out] byte[] value, ref uint length, uint flags);
}
