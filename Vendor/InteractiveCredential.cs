namespace Tmds.Ssh;

public sealed record Challenge(string Name, string Instructions, (string Label, bool Echo)[] Prompts);

// RFC 4256. Each response is obtained for this challenge only.
public sealed class InteractiveCredential(Func<Challenge, CancellationToken, Task<string[]>> prompt) : Credential
{
    internal static readonly Name Method = new("keyboard-interactive");
    public bool UsedAsFallback { get; private set; }

    internal async Task<AuthResult> AuthenticateAsync(UserAuthContext context, ConnectCancellation cancellation)
    {
        var ct = cancellation.Token;
        UsedAsFallback |= context.AuthResult is AuthResult.Failure or AuthResult.FailureMethodNotAllowed;
        context.StartAuth(Method);
        using (var request = context.SequencePool.RentPacket())
        {
            var writer = request.GetWriter();
            writer.WriteMessageId(MessageId.SSH_MSG_USERAUTH_REQUEST);
            writer.WriteString(context.UserName);
            writer.WriteString("ssh-connection");
            writer.WriteString(Method);
            writer.WriteString("");
            writer.WriteString("");
            await context.SendPacketAsync(request.Move(), ct).ConfigureAwait(false);
        }
        for (int round = 0; ; round++)
        {
            using var packet = await context.ReceivePacketAsync(ct).ConfigureAwait(false);
            if (packet.MessageId is MessageId.SSH_MSG_USERAUTH_FAILURE or MessageId.SSH_MSG_USERAUTH_SUCCESS)
                return context.AuthResult;
            if (round >= 12 || packet.MessageId != (MessageId)60)
                throw new InvalidDataException("交互式认证报文或轮数无效。");
            var challenge = Read(packet);
            cancellation.SuspendTimeout();
            string[] answers;
            try { answers = await prompt(challenge, ct).ConfigureAwait(false); }
            finally { cancellation.ResumeTimeout(); }
            if (answers.Length != challenge.Prompts.Length)
                throw new InvalidDataException("认证响应数量不匹配。");
            using var response = context.SequencePool.RentPacket();
            var writer = response.GetWriter();
            writer.WriteMessageId((MessageId)61);
            writer.WriteUInt32(answers.Length);
            foreach (var answer in answers)
                writer.WriteString(answer);
            Array.Clear(answers);
            await context.SendPacketAsync(response.Move(), ct).ConfigureAwait(false);
        }
    }

    static Challenge Read(Packet packet)
    {
        var reader = packet.GetReader();
        reader.ReadMessageId((MessageId)60);
        var title = reader.ReadUtf8String();
        var instructions = reader.ReadUtf8String();
        _ = reader.ReadUtf8String();
        var count = reader.ReadUInt32();
        if (count > 12 || title.Length > 512 || instructions.Length > 4096)
            throw new InvalidDataException("认证请求过长。");
        var prompts = new (string, bool)[count];
        for (int i = 0; i < count; i++)
        {
            var label = reader.ReadUtf8String();
            if (label.Length > 1024)
                throw new InvalidDataException("认证提示过长。");
            prompts[i] = (label, reader.ReadBoolean());
        }
        reader.ReadEnd();
        return new(title, instructions, prompts);
    }
}
