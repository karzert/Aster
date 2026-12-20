"""Temporary loopback-only SSH fixture. No command execution or external forwarding."""
import asyncio, asyncssh, sys, pathlib, tempfile, secrets, json, os

class Server(asyncssh.SSHServer):
    def password_auth_supported(self): return not (pathlib.Path(temp)/'no-password').exists()
    def validate_password(self, user, password):
        current = secret + '-changed' if (pathlib.Path(temp)/'rotate').exists() else secret
        return user == "tester" and password == current
    def kbdint_auth_supported(self): return True
    def get_kbdint_challenge(self, user, lang, submethods):
        self.step = 1
        return ('Loopback', 'Test only', '', [('Account', True)])
    def validate_kbdint_response(self, user, responses):
        if self.step == 1 and responses == [user]:
            self.step = 2
            return ('Loopback', 'Test only', '', [('Code', False)])
        return self.step == 2 and responses == [secret]
    def public_key_auth_supported(self): return True
    def validate_public_key(self, user, key):
        if (pathlib.Path(temp)/'reject').exists(): return False
        agent = pathlib.Path(temp)/'agent.pub'
        return user == "tester" and (key == client.convert_to_public() or
            (agent.exists() and key == asyncssh.read_public_key(agent)))
    def connection_requested(self, host, port, *_): return host == "127.0.0.1" and port in ports
    def server_requested(self, host, port): return host == "127.0.0.1" and 1024 < port < 65536

async def shell(p):
    if p.command or not p.term_type:
        p.exit(1)
        return
    p.stdout.write('\x1b[36mSSH  ·  本机隔离测试\x1b[0m\r\n')
    if len(sys.argv) > 1:
        p.stdout.write("tester@dev-01:~/app$ tail -f app.log\r\n")
        for message in (
            "09:30:00.108  DEBUG  Config loaded from /etc/app/service.conf",
            "09:30:00.127  INFO   服务已启动，正在监听 127.0.0.1:8080",
            "09:30:01.038  WARN   Cache response took 243 ms",
            "09:30:02.920  ERROR  Failed to open /var/log/app/archive.log",
            "09:30:03.001  FATAL  Worker stopped",
            "09:30:04.522  INFO   Worker restarted successfully",
            "\x1b[35m[server] 已保留服务端指定的颜色\x1b[0m",
        ):
            p.stdout.write(message + "\r\n")
        if len(sys.argv) > 2 and sys.argv[2] == 'history':
            for start in range(0, 40000, 500):
                p.stdout.write("".join(f"ssh-row-{n:05d} INFO server ready 中文\r\n"
                                       for n in range(start, start + 500)))
                await p.stdout.drain()
        p.stdout.write("tester@dev-01:~/app$ ")
    def prompt():
        w,h,*_ = p.get_terminal_size()
        if len(sys.argv) == 1:
            p.stdout.write(f"{w}x{h} > ")
    prompt()
    while True:
        try:
            text = await p.stdin.readline()
            if not text or text.strip() == "exit": break
            if len(sys.argv) > 1 and text.strip() == "aster-test-drop":
                p.channel.get_connection().abort()
                return
            p.stdout.write(text.strip()+"\r\n")
        except asyncssh.TerminalSizeChanged:
            pass
        except asyncssh.BreakReceived:
            pass
        prompt()
    p.exit(0)

async def main():
    root = pathlib.Path(temp)
    files = root/'home'
    files.mkdir()
    (files/'Documents').mkdir()
    (files/'readme.txt').write_text("Loopback SFTP\n")
    client.write_private_key(root/'key', passphrase=secret)
    client.write_private_key(root/'localkey')
    keys=[]
    for _ in range(2):
        keys.append(asyncssh.generate_private_key("ssh-ed25519"))
        s = await asyncssh.listen("127.0.0.1", 0, server_factory=Server,
            server_host_keys=[keys[-1]],
            process_factory=shell, sftp_factory=lambda ch: asyncssh.SFTPServer(ch,chroot=str(files)))
        ports.append(s.get_port())
        servers.append(s)
    (root/'known_hosts').write_text(f"[127.0.0.1]:{ports[0]} " + keys[0].export_public_key().decode())
    if len(sys.argv)>1:
        path=pathlib.Path(sys.argv[1])
        path.write_text(json.dumps(dict(port=ports[0],root=str(root),fingerprint=keys[0].get_fingerprint())))
        for i in range(1800):
            if not path.exists() or path.with_suffix('.stop').exists(): break
            await asyncio.sleep(1)
    else:
        env = dict(os.environ, TEST_PASSWORD=secret)
        test = await asyncio.create_subprocess_exec("dotnet","Tests/bin/Release/net10.0/Tests.dll",
            str(root),*(str(i) for i in ports),env=env)
        result = await test.wait()
    for s in servers:
        s.close()
        await s.wait_closed()
    return result if len(sys.argv)==1 else 0

if __name__=="__main__":
    servers,ports=[],[]
    client=asyncssh.generate_private_key('ssh-ed25519')
    secret=os.environ.pop('ASTER_UI_FIXTURE_SECRET', None) or secrets.token_urlsafe(24)
    with tempfile.TemporaryDirectory() as temp:
        sys.exit(asyncio.run(main()))
