using System.Buffers.Binary;
using System.IO.Pipes;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;

// One disposable key, available only to the current user's test process over a random pipe.
internal static class LoopbackAgent
{
    static byte[] Length(int n)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, n);
        return bytes;
    }
    static byte[] Field(byte[] bytes) => [.. Length(bytes.Length), .. bytes];

    internal static async Task ServeAsync(string directory, string name, CancellationToken ct)
    {
        var key = new Ed25519PrivateKeyParameters(new SecureRandom());
        var type = "ssh-ed25519"u8.ToArray();
        byte[] blob = [.. Field(type), .. Field(key.GeneratePublicKey().GetEncoded())];
        File.WriteAllText(Path.Combine(directory, "agent.pub"), "ssh-ed25519 " + Convert.ToBase64String(blob));
        using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        while (!ct.IsCancellationRequested)
        {
            await pipe.WaitForConnectionAsync(ct);
            try
            {
                byte[] header = new byte[4];
                while (true)
                {
                    await pipe.ReadExactlyAsync(header, ct);
                    int length = BinaryPrimitives.ReadInt32BigEndian(header);
                    if (length is < 1 or > 65536)
                        throw new InvalidDataException();
                    byte[] request = new byte[length];
                    await pipe.ReadExactlyAsync(request, ct);
                    byte[] response = [5];
                    if (request[0] == 11)
                        response = [12, .. Length(1), .. Field(blob), .. Field("loopback"u8.ToArray())];
                    if (request[0] == 13 && request.AsSpan(1).StartsWith(Field(blob)))
                    {
                        var offset = 1 + 4 + blob.Length;
                        int count = BinaryPrimitives.ReadInt32BigEndian(request.AsSpan(offset, 4));
                        if (count <= 0 || count != length - offset - 8)
                            throw new InvalidDataException();
                        var signer = new Ed25519Signer();
                        signer.Init(true, key);
                        signer.BlockUpdate(request, offset + 4, count);
                        response = [14, .. Field([.. Field(type), .. Field(signer.GenerateSignature())])];
                    }
                    await pipe.WriteAsync(Field(response), ct);
                    if (request[0] == 13)
                        return;
                }
            }
            catch (EndOfStreamException) { pipe.Disconnect(); }
        }
    }
}
