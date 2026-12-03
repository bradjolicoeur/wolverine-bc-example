using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace CoreBanking.DemoFixtures;

// Shared by the local preparation scripts. APIs still verify JWT signatures.
public static class LoadTestTokenFiles
{
    [DllImport("libc", SetLastError = true)] static extern int open(string path, int flags, int mode);
    [DllImport("libc", SetLastError = true)] static extern int fstat(int fd, IntPtr stat);
    [DllImport("libc")] static extern uint getuid();
    [DllImport("libc", SetLastError = true)] static extern int fsync(int fd);
    static int NoFollow => OperatingSystem.IsMacOS() ? 0x100 : 0x20000;
    static int NonBlock => OperatingSystem.IsMacOS() ? 4 : 0x800;
    static int DirectoryFlag => OperatingSystem.IsMacOS() ? 0x100000 : 0x10000;

    public static void RequireTenant(string tenant)
    {
        if (tenant is not ("demobank" or "harborcu"))
            throw new InvalidOperationException("Select a provisioned local tenant: demobank or harborcu.");
    }

    public static void ValidatePath(string path, string root)
    {
        if ((!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) ||
            RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64))
            throw new InvalidOperationException("This workflow requires x64 or arm64 Linux or macOS Unix file permissions.");
        if (!Path.IsPathFullyQualified(path))
            throw new InvalidOperationException("Use an absolute private Unix token-file path.");
        path = Path.GetFullPath(path);
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (path == root || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidOperationException("Token files must be outside this repository.");
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
            if (new FileInfo(current).LinkTarget is not null || new DirectoryInfo(current).LinkTarget is not null)
                throw new InvalidOperationException("Token paths must not contain symlinks.");
    }

    static FileStream Open(string path, int flags)
    {
        var fd = open(path, flags | NoFollow | NonBlock, 0);
        if (fd < 0) throw new IOException("Unable to open private token source.");
        return new FileStream(new SafeFileHandle((IntPtr)fd, true), FileAccess.Read);
    }

    static (uint Mode, uint Owner) Stat(FileStream stream)
    {
        var buffer = Marshal.AllocHGlobal(512);
        try
        {
            if (fstat(stream.SafeFileHandle.DangerousGetHandle().ToInt32(), buffer) != 0)
                throw new IOException("Unable to inspect private token source.");
            if (OperatingSystem.IsMacOS())
                return ((uint)(ushort)Marshal.ReadInt16(buffer, 4), (uint)Marshal.ReadInt32(buffer, 16));
            return RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                ? ((uint)Marshal.ReadInt32(buffer, 16), (uint)Marshal.ReadInt32(buffer, 24))
                : ((uint)Marshal.ReadInt32(buffer, 24), (uint)Marshal.ReadInt32(buffer, 28));
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    static FileStream PrivateDirectory(string path)
    {
        var directory = Open(Path.GetDirectoryName(path)!, DirectoryFlag);
        try
        {
            var info = Stat(directory);
            if ((info.Mode & 0xf000) != 0x4000 || info.Owner != getuid() || (info.Mode & 0xfff) != 0x1c0)
                throw new InvalidOperationException("Token directory must be user-owned with permissions 0700.");
            return directory;
        }
        catch { directory.Dispose(); throw; }
    }

    public static void PrepareDirectory(string path, string root)
    {
        if (OperatingSystem.IsWindows())
            throw new InvalidOperationException("This workflow requires Unix file permissions.");
        ValidatePath(path, root);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        ValidatePath(path, root);
        using var directory = PrivateDirectory(path);
    }

    public static Dictionary<string, string> Read(string path, string tenant, string root, int minimumLifetimeSeconds = 5)
    {
        RequireTenant(tenant);
        ValidatePath(path, root);
        using var directory = PrivateDirectory(path);
        using var file = Open(path, 0);
        var info = Stat(file);
        if ((info.Mode & 0xf000) != 0x8000 || info.Owner != getuid() ||
            (info.Mode & 0xfff) != 0x180 || file.Length > 40000)
            throw new InvalidOperationException("Token source must be a user-owned regular file with permissions 0600.");
        var buffer = new byte[40001];
        var length = file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (length > 40000) throw new InvalidOperationException("Invalid local token file; refresh tokens.");
        using var json = StrictJson(buffer.AsMemory(0, length));
        var tokens = new Dictionary<string, string>();
        foreach (var name in new[] { "Teller", "Operations" })
            tokens[name] = json.RootElement.GetProperty(name).GetString()
                ?? throw new InvalidOperationException("Invalid local token file; refresh tokens.");
        Validate(tokens, tenant, minimumLifetimeSeconds);
        return tokens;
    }

    public static void Validate(IReadOnlyDictionary<string, string> tokens, string tenant, int minimumLifetimeSeconds = 5)
    {
        RequireTenant(tenant);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var (name, role) in new[] { ("Teller", "teller"), ("Operations", "ops") })
        {
            try
            {
                var token = tokens[name];
                var parts = token.Split('.');
                if (token.Length > 18000 || token.Any(char.IsWhiteSpace) || parts.Length != 3 ||
                    parts.Any(string.IsNullOrEmpty) || !Regex.IsMatch(parts[1], @"\A[A-Za-z0-9_-]+\z"))
                    throw new FormatException();
                var payload = parts[1].Replace('-', '+').Replace('_', '/');
                using var json = StrictJson(Convert.FromBase64String(payload.PadRight((payload.Length + 3) / 4 * 4, '=')));
                var claims = json.RootElement;
                var audience = claims.GetProperty("aud");
                var roles = claims.GetProperty("roles").EnumerateArray().Select(x => x.GetString()).ToArray();
                if (claims.GetProperty("iss").GetString() != $"http://localhost:18080/realms/{tenant}" ||
                    claims.GetProperty("tenant_id").GetString() != tenant ||
                    claims.GetProperty("exp").GetInt64() <= now + minimumLifetimeSeconds ||
                    (claims.TryGetProperty("nbf", out var nbf) && nbf.GetInt64() > now) ||
                    string.IsNullOrEmpty(claims.GetProperty("sub").GetString()) ||
                    !(audience.ValueKind == JsonValueKind.String && audience.GetString() == "core-banking-api" ||
                      audience.ValueKind == JsonValueKind.Array && audience.EnumerateArray().Any(x => x.GetString() == "core-banking-api")) ||
                    !roles.Contains(role) || roles.Contains("customer"))
                    throw new FormatException();
            }
            catch (Exception)
            {
                throw new InvalidOperationException($"{name} token must have the selected local tenant/issuer, API audience, {role} role and at least {minimumLifetimeSeconds} seconds of remaining lifetime; refresh local tokens.");
            }
        }
    }

    public static void Write(string path, IReadOnlyDictionary<string, string> tokens, string tenant, string root,
        int minimumLifetimeSeconds = 5)
    {
        if (OperatingSystem.IsWindows())
            throw new InvalidOperationException("This workflow requires Unix file permissions.");
        Validate(tokens, tenant, minimumLifetimeSeconds);
        PrepareDirectory(path, root);
        var scratch = Path.Combine(Path.GetDirectoryName(path)!, $".tokens-{Guid.NewGuid():N}.json");
        try
        {
            using (var file = new FileStream(scratch, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            }))
            {
                File.SetUnixFileMode(file.SafeFileHandle, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                JsonSerializer.Serialize(file, tokens);
                file.Flush(true);
            }
            ValidatePath(path, root);
            using var directory = PrivateDirectory(path);
            File.Move(scratch, path, overwrite: true);
            if (fsync(directory.SafeFileHandle.DangerousGetHandle().ToInt32()) != 0)
                throw new IOException("Unable to sync private token directory.");
        }
        finally { File.Delete(scratch); }
    }

    public static JsonDocument StrictJson(ReadOnlyMemory<byte> bytes)
    {
        var json = JsonDocument.Parse(bytes);
        try { Check(json.RootElement); return json; }
        catch { json.Dispose(); throw; }

        static void Check(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Object)
            {
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in value.EnumerateObject())
                {
                    if (!names.Add(property.Name)) throw new JsonException("Duplicate JSON property.");
                    Check(property.Value);
                }
            }
            else if (value.ValueKind == JsonValueKind.Array)
                foreach (var item in value.EnumerateArray()) Check(item);
        }
    }
}
