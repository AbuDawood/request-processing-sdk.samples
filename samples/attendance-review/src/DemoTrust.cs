using System.Diagnostics;
using System.Net;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using RequestProcessing.Core.RemoteCapability;

namespace AttendanceSample;

/// <summary>Local setup and the immutable service identity for one of two independently running demo APIs.</summary>
public sealed class DemoTrust : IDisposable
{
    /// <summary>Application identifier shared by the installed trigger and decision.</summary>
    public const string Application = "attendance";
    /// <summary>Fresh run namespace for the sample that uses service-scoped approvals.</summary>
    internal const string DefaultRun = "demo-serviceid";
    internal const string Server = "timekeeping";
    internal const string EnvironmentId = "sample";
    /// <summary>Service that owns referral publication and verification of the original message.</summary>
    internal const string Referrals = "referrals";
    /// <summary>Service that owns movement reads, decisions and their receipts.</summary>
    internal const string Movements = "movements";
    private const string Decision = "presence.apply-decision";
    private static readonly RemoteGrant Referral = new(Application, Referrals, RemoteDirection.ToWorkflow, "publish", "presence.referred", 1);
    private static readonly RemoteGrant[] Grants =
    [
        Referral, new(Application, null, RemoteDirection.ToBusiness, "manifest", "manifest", 1),
        new(Application, Movements, RemoteDirection.ToBusiness, "invoke", "movement.read", 1),
        new(Application, Referrals, RemoteDirection.ToBusiness, "invoke", "presence.original", 1),
        new(Application, Movements, RemoteDirection.ToBusiness, "invoke", Decision, 1),
        new(Application, Movements, RemoteDirection.ToBusiness, "receipt", Decision, 1)
    ];

    private static readonly RemoteCaller[] Callers = Grants.Where(g => g.Scope == "invoke")
        .Select(g => new RemoteCaller(EnvironmentId, Server, g.Application, g.ServiceId!, g.Operation, g.Version)).ToArray();

    private sealed record Installation(int Port, string Manifest, string BusinessHash, string WorkflowHash);
    private readonly X509Certificate2 certificate;
    private readonly IDataProtector approval;
    private readonly string history;
    private readonly RemotePin[] pins;

    /// <summary>Gets this host's independent relationship and grant store.</summary>
    public RemoteTrust Trust
    {
        get;
    }

    /// <summary>Gets the installed owner referral permission.</summary>
    public RemoteGrant Publish => Referral;

    /// <summary>Gets the original reviewed operation without selecting another version.</summary>
    /// <param name="serviceId">Owner of the installed operation inside Attendance.</param>
    /// <param name="operation">One exact private operation.</param>
    /// <returns>The protected pin loaded at host startup.</returns>
    public RemotePin Pin(string serviceId, string operation)
    {
        var caller = new RemoteCaller(EnvironmentId, Server, Application, serviceId, operation, 1);
        return pins.Single(p => p.Caller == caller);
    }

    /// <summary>Creates a fresh protected directory or checks the named run before opening its resources.</summary>
    /// <param name="path">Absolute per-run path under the sample.</param>
    /// <param name="setup">Only explicit installation may allocate storage.</param>
    /// <returns>The checked local path.</returns>
    internal static string Storage(string path, bool setup)
    {
        var root = new DirectoryInfo(path);
        for (var item = root; item != null; item = item.Parent)
            if (item.LinkTarget != null || item.Exists && (item.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Choose a local sample directory without links.");
        if (!root.Exists)
        {
            if (!setup)
                throw new InvalidOperationException("Run setup for a new private sample first.");
            if (OperatingSystem.IsWindows())
            {
                using var identity = WindowsIdentity.GetCurrent();
                var permissions = new DirectorySecurity();
                permissions.SetAccessRuleProtection(true, false);
                permissions.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                root.Parent!.Create();
                root.Create(permissions);
            }
            else
                Directory.CreateDirectory(root.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        if (OperatingSystem.IsWindows())
        {
            using var identity = WindowsIdentity.GetCurrent();
            var security = root.GetAccessControl();
            var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>();
            foreach (var rule in rules)
                if (!rule.IdentityReference.Equals(identity.User))
                    throw new InvalidOperationException("Use a fresh private sample run.");
            if (!security.AreAccessRulesProtected)
                throw new InvalidOperationException("Use a fresh private sample run.");
        }
        else if ((File.GetUnixFileMode(root.FullName) & (UnixFileMode)0x3f) != 0)
            throw new InvalidOperationException("Use an owner-only sample directory.");
        return root.FullName;
    }

    /// <summary>Installs a numeric loopback pair once and opens only the selected host's durable identity.</summary>
    /// <param name="root">Private run directory.</param>
    /// <param name="port">First of four consecutive loopback ports.</param>
    /// <param name="side">Local service role.</param>
    /// <param name="setup">Explicit sample provisioning mode.</param>
    /// <param name="digest">Local Attendance contract fingerprint, omitted by the consumer.</param>
    internal DemoTrust(string root, int port, RemoteSide side, bool setup, string? digest = null)
    {
        var file = Path.Combine(root, "installation.json");
        if (!File.Exists(file))
        {
            if (!setup || side != RemoteSide.Business || digest == null ||
                File.Exists(Path.Combine(root, "attendance.db")) || File.Exists(Path.Combine(root, "inbox.db")))
                throw new InvalidOperationException("Set up both hosts in a fresh run.");
            var installation = new Installation(port, digest, Issue(root, RemoteSide.Business), Issue(root, RemoteSide.Workflow));
            using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            JsonSerializer.Serialize(output, installation);
        }
        var installed = JsonSerializer.Deserialize<Installation>(File.ReadAllBytes(file)) ?? throw new InvalidDataException();
        bool business = side == RemoteSide.Business;
        if (port != installed.Port || business && installed.Manifest != digest)
            throw new InvalidOperationException("The approved sample ports or contract have changed.");
        var provider = Keys(root, side);
        var directory = Path.Combine(root, side.ToString());
        var key = provider.CreateProtector("loopback-tls").Unprotect(File.ReadAllBytes(Path.Combine(directory, "listener.bin")));
        try
        {
            certificate = X509CertificateLoader.LoadPkcs12(key, null, X509KeyStorageFlags.UserKeySet);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
        if (certificate.GetCertHashString(HashAlgorithmName.SHA256) != (business ? installed.BusinessHash : installed.WorkflowHash)
            || certificate.NotAfter.ToUniversalTime() <= DateTime.UtcNow)
            throw new InvalidOperationException("Certificate is expired or differs from the installed identity. Use a new run.");
        Trust = new RemoteTrust(Path.Combine(directory, "trust"), provider, side, EnvironmentId, Server,
            new Uri($"https://127.0.0.1:{port + 3}/"), new Uri($"https://127.0.0.1:{port + 2}/"),
            Grants, installed.Manifest, loopbackCertificateSha256: business ? installed.WorkflowHash : installed.BusinessHash);
        history = Path.Combine(directory, "bindings.bin");
        approval = provider.CreateProtector("publisher", installed.Manifest, Trust.Business.AbsoluteUri);
        pins = !business && File.Exists(history)
            ? JsonSerializer.Deserialize<RemotePin[]>(approval.Unprotect(File.ReadAllBytes(history))) ?? throw new InvalidDataException()
            : [];
        if (Trust.Active)
        {
            try
            {
                foreach (var grant in Grants)
                    Trust.Demand(grant);
            }
            catch (RemoteTrustException error)
            {
                throw new InvalidOperationException("An installed sample grant is disabled.", error);
            }
        }
        if (Trust.Active && !business)
        {
            _ = new RemoteBindings(pins);
            if (pins.Length != Callers.Length)
                throw new InvalidDataException("The installed service approvals changed.");
            foreach (var caller in Callers)
            {
                var pin = pins.Single(p => p.Caller == caller);
                if (pin.Manifest != Trust.ManifestDigest || pin.Address != Trust.Business || pin.Revision != 1 || pin.Publisher != "inbox")
                    throw new InvalidDataException("A retained approval does not match this installation.");
            }
        }
    }

    private static IDataProtectionProvider Keys(string root, RemoteSide side) =>
        DataProtectionProvider.Create(Directory.CreateDirectory(Path.Combine(root, side.ToString(), "keys")), options =>
        {
            options.SetApplicationName("attendance-example-" + side);
            if (OperatingSystem.IsWindows())
                options.ProtectKeysWithDpapi();
        });

    private static string Issue(string root, RemoteSide side)
    {
        var protector = Keys(root, side).CreateProtector("loopback-tls");
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=127.0.0.1", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(7));
        var bytes = cert.Export(X509ContentType.Pfx);
        try
        {
            using var stream = new FileStream(Path.Combine(root, side.ToString(), "listener.bin"), FileMode.CreateNew);
            stream.Write(protector.Protect(bytes));
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        return cert.GetCertHashString(HashAlgorithmName.SHA256);
    }

    /// <summary>Configures separate loopback listeners without installing a certificate in the machine trust store.</summary>
    /// <param name="builder">Current host.</param>
    /// <param name="port">First public loopback port.</param>
    /// <param name="privateOnly">Pairing uses only the private listener.</param>
    internal void Configure(WebApplicationBuilder builder, int port, bool privateOnly)
    {
        var business = Trust.Side == RemoteSide.Business;
        builder.WebHost.ConfigureKestrel(options =>
        {
            if (!privateOnly)
                options.Listen(IPAddress.Loopback, business ? port : port + 1);
            options.Listen(IPAddress.Loopback, business ? port + 2 : port + 3, endpoint => endpoint.UseHttps(certificate));
        });
        builder.Services.AddSingleton(this);
        builder.Services.AddSingleton(Trust);
        if (!business)
            builder.Services.AddSingleton(_ => new RemoteClient(Trust));
    }

    /// <summary>Refuses plaintext SDK traffic and restricts TLS to enrolled SDK paths.</summary>
    /// <param name="app">Application owning the service endpoint.</param>
    internal void Mount(WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            if (context.Request.IsHttps != context.Request.Path.StartsWithSegments("/remote"))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            await next();
        });
        app.MapRemoteEnrollment(Trust);
        if (Trust.Side == RemoteSide.Business)
            app.MapRemoteCapabilityEndpoints(Trust);
    }

    /// <summary>Runs the business callback until Inbox has completed authenticated discovery.</summary>
    /// <param name="app">The actual Attendance host in pairing mode.</param>
    /// <returns>Completion of the one-use exchange through the setup pipe.</returns>
    internal async Task AcceptAsync(WebApplication app)
    {
        if (!Console.IsInputRedirected || Trust.Active)
            throw new InvalidOperationException("Pair only during initial setup.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var ct = timeout.Token;
        await app.StartAsync(ct);
        try
        {
            var invitation = new RemoteInvitation(await Console.In.ReadLineAsync(ct) ?? throw new InvalidDataException());
            await Trust.PairAsync(invitation, ct);
            Console.WriteLine("Paired");
            if (await Console.In.ReadLineAsync(ct) != "Finished")
                throw new InvalidOperationException("Discovery interrupted.");
        }
        finally { await app.StopAsync(CancellationToken.None); }
    }

    /// <summary>Enlists the real Attendance binary once. A restart must restore the existing relationship.</summary>
    /// <param name="app">Inbox enrollment callback and caller services.</param>
    /// <param name="project">Inbox project directory.</param>
    /// <param name="name">Local run identifier.</param>
    /// <param name="port">Public loopback port group.</param>
    /// <returns>Completion after persisting reviewed bindings for the original deployment.</returns>
    internal async Task EnrollAsync(WebApplication app, string project, string name, int port)
    {
        if (Trust.Active)
            return;
        if (Trust.History().Count != 0 || File.Exists(history))
            throw new InvalidOperationException("Never re-enroll a disabled or interrupted run automatically.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var ct = timeout.Token;
        var owner = Path.GetFullPath("../Attendance.Api/bin/Release-Remote/net10.0/Attendance.Api.dll", project);
        await app.StartAsync(ct);
        try
        {
            using var child = Process.Start(new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                ArgumentList = { owner, "--run", name, "--port", port.ToString(), "--pair", "true" }
            }) ?? throw new InvalidOperationException("Attendance did not start.");
            try
            {
                var invitation = Trust.Invite("inbox", TimeSpan.FromSeconds(30), TimeSpan.FromDays(7));
                await child.StandardInput.WriteLineAsync(invitation.Export());
                while (await child.StandardOutput.ReadLineAsync(ct) is { } line)
                    if (line == "Paired")
                        break;
                if (!Trust.Active)
                    throw new InvalidOperationException("Enrollment did not complete.");
                var client = app.Services.GetRequiredService<RemoteClient>();
                var manifest = await client.DiscoverAsync(Application, ct);
                if (manifest.Digest != Trust.ManifestDigest || manifest.Operations.Length != Callers.Length + 1 ||
                    !manifest.Operations.Any(o => o.ServiceId == Publish.ServiceId && o.Kind == RestOperation.Referral &&
                        o.Operation == Publish.Operation && o.Version == Publish.Version))
                    throw new InvalidDataException("The installed trigger or manifest changed.");
                var approved = Callers.Select(caller =>
                {
                    var description = manifest.Operations.Single(o => o.ServiceId == caller.ServiceId &&
                        o.Operation == caller.Operation && o.Version == caller.Version);
                    var isDecision = caller.ServiceId == Movements && caller.Operation == Decision;
                    if (description.Kind != (isDecision ? RestOperation.Execute : RestOperation.Selected) ||
                        description.Receipt != isDecision || description.Grant != "invoke")
                        throw new InvalidDataException("The operation differs from the sample policy.");
                    return new RemotePin(caller, Trust.Business, manifest.Digest, description.Digest, 1, "inbox");
                }).ToArray();
                using (var file = new FileStream(history, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    file.Write(approval.Protect(JsonSerializer.SerializeToUtf8Bytes(approved)));
                await child.StandardInput.WriteLineAsync("Finished");
                await child.WaitForExitAsync(ct);
                if (child.ExitCode != 0)
                    throw new InvalidOperationException("Attendance pairing did not finish.");
            }
            finally
            {
                child.StandardInput.Close();
                if (!child.HasExited && !child.WaitForExit(3000))
                    child.Kill();
            }
        }
        finally { await app.StopAsync(CancellationToken.None); }
    }

    /// <inheritdoc />
    public void Dispose() => certificate.Dispose();
}
