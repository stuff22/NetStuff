namespace NetStuff.Services;

/// <summary>
/// Gerätezustand für den System-Check auf iPhone/iPad (Platform.DeviceHealth, iOS: UIKit/LocalAuthentication).
/// Nur Rohdaten – bewertet wird in <see cref="SystemChecker"/>. null = nicht ermittelbar.
/// </summary>
public sealed class DeviceHealth
{
    /// <summary>„iPhone“ oder „iPad“.</summary>
    public string Kind { get; init; }
    /// <summary>Modellkennung, z. B. „iPhone16,1“.</summary>
    public string Model { get; init; }
    public string SystemName { get; init; }
    public string SystemVersion { get; init; }
    public long? MemoryBytes { get; init; }
    public TimeSpan? Uptime { get; init; }
    public long? StorageFree { get; init; }
    public long? StorageTotal { get; init; }
    /// <summary>0…1, null = unbekannt (z. B. Simulator).</summary>
    public double? BatteryLevel { get; init; }
    public bool? BatteryCharging { get; init; }
    public bool LowPowerMode { get; init; }
    /// <summary>0 normal, 1 erhöht, 2 hoch, 3 kritisch.</summary>
    public int ThermalState { get; init; }
    /// <summary>Gerätecode gesetzt (ohne Code sind die Daten nicht durch die Verschlüsselung geschützt).</summary>
    public bool? PasscodeSet { get; init; }
    /// <summary>„Face ID“, „Touch ID“, „Optic ID“ oder "" (keine bzw. nicht eingerichtet).</summary>
    public string Biometry { get; init; }
    /// <summary>Biometrie vorhanden, aber nicht eingerichtet.</summary>
    public bool BiometryNotEnrolled { get; init; }
}
