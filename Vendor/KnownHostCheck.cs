using Microsoft.Extensions.Logging.Abstractions;

namespace Tmds.Ssh;

// Secondary, read-only check. The caller still verifies its own saved fingerprint.
public static class KnownHostCheck
{
    public static KnownHostResult Check(string file, SshConnectionInfo connection)
    {
        var keys = new TrustedHostKeys();
        KnownHostsFile.AddHostKeysFromFile(file, keys, connection.HostName, null, connection.Port, NullLogger<SshClient>.Instance);
        var key = connection.ServerKey;
        return keys.IsTrusted(key.Key, key.CertificateInfo?.IssuerKey);
    }
}
