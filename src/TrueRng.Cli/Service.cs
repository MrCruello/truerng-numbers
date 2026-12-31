using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.ServiceProcess;
using System.Text.Json;
using System.Text.RegularExpressions;
using TrueRng.Core.Generators;
using TrueRng.Web;
using Microsoft.Win32;

namespace TrueRng.Cli;

/// <summary>Installs and removes the web interface as a Windows service, running as the limited LocalService account.</summary>
[SupportedOSPlatform("windows")]
internal static partial class Service
{
    private const string Name = "TrueRngWeb", Key = @"SYSTEM\CurrentControlSet\Services\" + Name;
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "TrueRngNumbers"),
        Program = Path.Combine(Folder, "truerng-cli.exe");

    public static async Task Install(WebSettings web, string? portName, bool demo, CancellationToken ct)
    {
        RequireAdministrator();
        if (portName is not null && !ComPort().IsMatch(portName)) throw new SettingException("--port-name must look like COM5.");
        if (ImagePath() is not null) throw new SettingException($"A service named {Name} is already installed. Run \"truerng-cli service uninstall\" first.");
        string source = Environment.ProcessPath!;
        if (!Path.GetFileName(source).Equals("truerng-cli.exe", StringComparison.OrdinalIgnoreCase)) throw new SettingException("Run this from truerng-cli.exe.");
        if (File.Exists(Program) && !Path.GetFullPath(source).Equals(Program, StringComparison.OrdinalIgnoreCase))
            throw new SettingException($"{Program} already exists, but not as part of an installed service. Check it, remove it, and try again.");

        try
        {
            using var port = new TcpListener(IPAddress.Loopback, web.Port) { ExclusiveAddressUse = true };
            port.Start();
        }
        catch (SocketException) { throw new IOException($"Port {web.Port} is already in use or not allowed. Choose another one."); }

        string command = $"\"{Program}\" serve --port {web.Port}" + (web.PublicUrl is null ? "" : $" --public-url {web.PublicUrl.AbsoluteUri}")
            + (portName is null ? "" : $" --port-name {portName}") + (demo ? " --demo" : "");
        // Program Files, because the service account can't read a user's folders, and ordinary users can't replace the program there.
        Directory.CreateDirectory(Folder);
        if (!File.Exists(Program)) File.Copy(source, Program);
        try
        {
            Sc("create", Name, "binPath=", command, "start=", "auto", "obj=", @"NT AUTHORITY\LocalService", "DisplayName=", "TrueRNG Numbers (web)");
            Sc("description", Name, $"Web interface for a TrueRNG3 stick, on 127.0.0.1:{web.Port}. It has no sign-in: use it behind a reverse proxy.");
            Sc("failure", Name, "reset=", "86400", "actions=", "restart/60000");
            using (var service = new ServiceController(Name))
            {
                service.Start();
                service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(60));
            }
            await CheckAnswers(web, ct);
        }
        catch
        {
            if (ImagePath() is not null) Remove();
            else DeleteProgram();
            throw;
        }
        Console.WriteLine($"Installed and running at {web.LocalUrl}. It starts with Windows.");
    }

    public static void Uninstall()
    {
        RequireAdministrator();
        if (ImagePath() is not string image) throw new SettingException("The service is not installed.");
        if (!image.StartsWith($"\"{Program}\" serve ", StringComparison.OrdinalIgnoreCase)) throw new SettingException($"The {Name} service was not created by this program, so it was left alone.");
        Remove();
        Console.WriteLine("Uninstalled.");
    }

    private static void Remove()
    {
        using (var service = new ServiceController(Name))
        {
            if (service.Status is not ServiceControllerStatus.Stopped)
            {
                if (service.Status is not ServiceControllerStatus.StopPending) service.Stop();
                service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(60));
            }
        }
        Sc("delete", Name);
        DeleteProgram();
    }

    private static void DeleteProgram()
    {
        if (Program.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"You can now delete {Folder}.");
            return;
        }
        // Windows can hold the file for a moment after the service has stopped.
        for (int i = 0; File.Exists(Program); i++)
            try { File.Delete(Program); }
            catch (Exception e) when (i < 20 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(250); }
        if (Directory.Exists(Folder) && !Directory.EnumerateFileSystemEntries(Folder).Any()) Directory.Delete(Folder);
    }

    /// <summary>Windows reports a service as running before the port is open, so ask the page itself.</summary>
    private static async Task CheckAnswers(WebSettings web, CancellationToken ct)
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(5) };
        for (int i = 0; ; i++)
            try
            {
                var status = await http.GetFromJsonAsync<JsonElement>(web.LocalUrl + "api/status", ct);
                if (status.TryGetProperty("version", out _)) return;
                throw new IOException("Something else is answering on that port.");
            }
            catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                if (i == 20) throw new IOException($"The service started but does not answer on port {web.Port}. The port may be in use, so it was removed again.");
                await Task.Delay(500, ct);
            }
    }

    private static void RequireAdministrator()
    {
        if (!Environment.IsPrivilegedProcess) throw new SettingException("This needs an administrator prompt: right-click Terminal and choose Run as administrator.");
    }

    private static string? ImagePath()
    {
        using var key = Registry.LocalMachine.OpenSubKey(Key);
        return key?.GetValue("ImagePath") as string;
    }

    private static void Sc(params string[] args)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe")) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in args) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        string output = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new IOException($"Windows refused to change the service: {output}", new Win32Exception(p.ExitCode));
    }

    [GeneratedRegex(@"^(?i:COM)[0-9]{1,3}\z")]
    private static partial Regex ComPort();
}
