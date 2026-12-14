using System.Runtime.InteropServices;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Storage.Streams;

internal sealed record BatteryReading(string Id, string Name, int? Level);

internal static class BatteryReader
{
    private const string EndpointContainer = "System.Devices.Aep.ContainerId";
    private const string EndpointConnected = "System.Devices.Aep.IsConnected";

    private static string LowEnergySelector() => BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected);
    private static string ClassicSelector() => BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected);

    internal static DeviceWatcher[] WatchConnections() =>
        [CreateWatcher(LowEnergySelector()), CreateWatcher(ClassicSelector())];

    private static DeviceWatcher CreateWatcher(string selector) =>
        DeviceInformation.CreateWatcher(selector, [EndpointConnected], DeviceInformationKind.AssociationEndpoint);

    internal static async Task<BatteryReading[]> ReadAsync()
    {
        var lowEnergy = FindConnectedAsync(LowEnergySelector());
        var classic = FindConnectedAsync(ClassicSelector());
        await Task.WhenAll(lowEnergy, classic);
        if (lowEnergy.Result.Count == 0 && classic.Result.Count == 0) return [];
        var windows = await Task.Run(WindowsBatteryProperties.Read);
        var readings = await Task.WhenAll(lowEnergy.Result.Select(endpoint => ReadEndpointAsync(endpoint, windows, true))
            .Concat(classic.Result.Select(endpoint => ReadEndpointAsync(endpoint, windows, false))));
        return readings.GroupBy(reading => reading.Id).Select(group => group.FirstOrDefault(item => item.Level.HasValue) ?? group.First()).ToArray();
    }

    private static Task<DeviceInformationCollection> FindConnectedAsync(string selector) =>
        DeviceInformation.FindAllAsync(selector, [EndpointContainer], DeviceInformationKind.AssociationEndpoint).AsTask();

    private static async Task<BatteryReading> ReadEndpointAsync(DeviceInformation endpoint, WindowsBatteryProperties.Reading[] windows, bool lowEnergy)
    {
        endpoint.Properties.TryGetValue(EndpointContainer, out var container);
        bool hasContainer = container is Guid id && id != Guid.Empty;
        var matching = hasContainer
            ? windows.Where(item => Equals(item.Container, container)).Select(item => item.Level).Distinct().Take(2).ToArray()
            : [];
        string key = hasContainer ? container!.ToString()! : endpoint.Id;
        if (matching is [var battery])
            return new BatteryReading(key, endpoint.Name, battery);
        if (lowEnergy)
            return (await ReadDeviceAsync(endpoint)) with { Id = key };
        return new BatteryReading(key, endpoint.Name, null);
    }

    private static async Task<BatteryReading> ReadDeviceAsync(DeviceInformation device)
    {
        int? level = null;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            using var bluetooth = await BluetoothLEDevice.FromIdAsync(device.Id).AsTask(timeout.Token);
            if (bluetooth?.ConnectionStatus == BluetoothConnectionStatus.Connected)
            {
                var services = await bluetooth.GetGattServicesForUuidAsync(
                    GattServiceUuids.Battery, BluetoothCacheMode.Cached).AsTask(timeout.Token);
                try
                {
                    if (services.Status != GattCommunicationStatus.Success)
                        return new BatteryReading(device.Id, device.Name, null);
                    foreach (var service in services.Services)
                    {
                        var characteristics = await service.GetCharacteristicsForUuidAsync(
                            GattCharacteristicUuids.BatteryLevel, BluetoothCacheMode.Cached).AsTask(timeout.Token);
                        if (characteristics.Status != GattCommunicationStatus.Success) continue;
                        foreach (var characteristic in characteristics.Characteristics)
                        {
                            var value = await characteristic.ReadValueAsync(BluetoothCacheMode.Uncached).AsTask(timeout.Token);
                            if (value.Status != GattCommunicationStatus.Success || value.Value?.Length != 1) continue;
                            using var data = DataReader.FromBuffer(value.Value);
                            byte measured = data.ReadByte();
                            if (measured <= 100 && (level is null || measured < level)) level = measured;
                        }
                    }
                }
                finally
                {
                    foreach (var service in services.Services) service.Dispose();
                }
            }
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException or OperationCanceledException or InvalidOperationException)
        {
            // Some connected devices do not expose Battery Service to desktop apps.
        }
        return new BatteryReading(device.Id, device.Name, level);
    }
}
