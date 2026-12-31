using System.IO.Ports;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace TrueRng.Core.Device;

/// <summary>An open serial port. Failures surface as the framework's own I/O exceptions.</summary>
public interface ISerialLink : IDisposable
{
    /// <summary>The TrueRNG3 sends data only while DTR is on.</summary>
    bool Dtr { set; }
    /// <summary>Waits for at least one byte and returns how many arrived.</summary>
    int Read(byte[] buffer, int offset, int count);
    /// <summary>Throws away everything received but not yet read.</summary>
    void Discard();
}

/// <summary>The serial port calls the app needs. Faked in tests.</summary>
public interface ISerialDriver
{
    /// <summary>Names of the ports that belong to connected TrueRNG sticks, such as COM5.</summary>
    IReadOnlyList<string> List();
    ISerialLink Open(string port);
}

/// <summary>Windows serial ports. Windows supplies the driver (usbser.sys) for the stick.</summary>
public sealed class WindowsSerialDriver : ISerialDriver
{
    private const string UsbKey = @"SYSTEM\CurrentControlSet\Enum\USB", StickId = "VID_04D8&PID_F5FE";

    public IReadOnlyList<string> List() =>
        OperatingSystem.IsWindows() ? Find() : throw new NoiseException("TrueRNG3 sticks are only supported on Windows.");

    // Asks for the USB ID rather than trying every COM port, so no other device is ever opened or read.
    [SupportedOSPlatform("windows")]
    private static List<string> Find()
    {
        var found = new List<string>();
        using var usb = Registry.LocalMachine.OpenSubKey(UsbKey);
        if (usb is null) return found;
        foreach (string id in usb.GetSubKeyNames().Where(IsStick))
        {
            using var device = usb.OpenSubKey(id);
            foreach (string instance in device?.GetSubKeyNames() ?? [])
            {
                // The registry remembers sticks that were unplugged long ago.
                if (CM_Locate_DevNodeW(out _, $@"USB\{id}\{instance}", 0) != 0) continue;
                using var settings = device!.OpenSubKey(instance + @"\Device Parameters");
                if (settings?.GetValue("PortName") is string { Length: > 0 } port) found.Add(port);
            }
        }
        return [.. found.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p.Length).ThenBy(p => p, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Matches the stick's own USB ID, also when Windows adds a revision or interface number.</summary>
    internal static bool IsStick(string id) =>
        id.Equals(StickId, StringComparison.OrdinalIgnoreCase) || id.StartsWith(StickId + "&", StringComparison.OrdinalIgnoreCase);

    public ISerialLink Open(string port) => new Link(port);

    /// <summary>Succeeds only for a device that is connected now.</summary>
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);

    private sealed class Link : ISerialLink
    {
        private readonly SerialPort _port;

        public Link(string name)
        {
            // The baud rate means nothing to a USB-only device. This is the default the vendor's example uses.
            // The Pro models take a sequence of 110 and 300 baud as a command, so those are best avoided.
            _port = new SerialPort(name, 9600, Parity.None, 8, StopBits.One)
            {
                Handshake = Handshake.None, RtsEnable = true, ReadTimeout = 2000, ReadBufferSize = 1 << 16,
            };
            try { _port.Open(); }
            catch { _port.Dispose(); throw; }
        }

        public bool Dtr { set => _port.DtrEnable = value; }
        public int Read(byte[] buffer, int offset, int count) => _port.Read(buffer, offset, count);
        public void Discard() => _port.DiscardInBuffer();
        public void Dispose() => _port.Dispose();
    }
}
