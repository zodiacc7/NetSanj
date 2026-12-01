"""
پروکسی تست محلی برای آزمایش NetSanj
  • SOCKS5 بدون احراز هویت : 10808
  • SOCKS5 با نام کاربری/رمز : 10810  (RFC 1929 — user=test, pass=test)
  • HTTP CONNECT بدون Auth   : 10809
  • HTTP CONNECT با Basic    : 10811  (user=test, pass=test)
اجرا:  python tests/proxy_servers.py
"""
import asyncio, struct, base64, sys

AUTH_USER, AUTH_PASS = "test", "test"

async def pipe(r, w):
    try:
        while True:
            data = await r.read(65536)
            if not data:
                break
            w.write(data)
            await w.drain()
    except Exception:
        pass
    finally:
        try: w.close()
        except Exception: pass

async def socks5(cr, cw, require_auth=False):
    try:
        head = await cr.readexactly(2)
        n = head[1]
        methods = await cr.readexactly(n)
        if require_auth:
            if 0x02 not in methods:
                cw.write(b"\x05\xff"); await cw.drain(); return
            cw.write(b"\x05\x02"); await cw.drain()
            ver = await cr.readexactly(2)
            u = (await cr.readexactly(ver[1])).decode()
            pl = (await cr.readexactly(1))[0]
            p = (await cr.readexactly(pl)).decode()
            ok = (u == AUTH_USER and p == AUTH_PASS)
            cw.write(bytes([0x01, 0x00 if ok else 0x01])); await cw.drain()
            if not ok:
                return
        else:
            if 0x00 not in methods:
                cw.write(b"\x05\xff"); await cw.drain(); return
            cw.write(b"\x05\x00"); await cw.drain()
        req = await cr.readexactly(4)
        atyp = req[3]
        if atyp == 1:
            host = ".".join(str(b) for b in await cr.readexactly(4))
        elif atyp == 3:
            l = (await cr.readexactly(1))[0]
            host = (await cr.readexactly(l)).decode()
        else:
            host = "::1"
            await cr.readexactly(16)
        port = struct.unpack(">H", await cr.readexactly(2))[0]
        try:
            rr, rw = await asyncio.open_connection(host, port)
        except Exception:
            cw.write(b"\x05\x05\x00\x01\x00\x00\x00\x00\x00\x00"); await cw.drain(); return
        cw.write(b"\x05\x00\x00\x01\x00\x00\x00\x00\x00\x00"); await cw.drain()
        await asyncio.gather(pipe(cr, rw), pipe(rr, cw))
    except Exception:
        pass
    finally:
        try: cw.close()
        except Exception: pass

async def http_connect(cr, cw, require_auth=False):
    try:
        line = await cr.readline()
        auth = None
        while True:
            h = await cr.readline()
            if h in (b"\r\n", b"\n", b""):
                break
            if h.lower().startswith(b"proxy-authorization:"):
                auth = h.split(b":", 1)[1].strip().decode()
        if require_auth:
            expected = "Basic " + base64.b64encode(f"{AUTH_USER}:{AUTH_PASS}".encode()).decode()
            if auth != expected:
                cw.write(b"HTTP/1.1 407 Proxy Authentication Required\r\nContent-Length: 0\r\n\r\n")
                await cw.drain()
                return
        method, target, _ = line.decode().split()
        host, port = target.rsplit(":", 1)
        rr, rw = await asyncio.open_connection(host, int(port))
        cw.write(b"HTTP/1.1 200 Connection established\r\n\r\n"); await cw.drain()
        await asyncio.gather(pipe(cr, rw), pipe(rr, cw))
    except Exception:
        try:
            cw.write(b"HTTP/1.1 502 Bad Gateway\r\n\r\n"); await cw.drain()
        except Exception: pass
    finally:
        try: cw.close()
        except Exception: pass

async def main():
    s1 = await asyncio.start_server(lambda r, w: socks5(r, w, False), "0.0.0.0", 10808)
    s2 = await asyncio.start_server(lambda r, w: http_connect(r, w, False), "0.0.0.0", 10809)
    s3 = await asyncio.start_server(lambda r, w: socks5(r, w, True), "0.0.0.0", 10810)
    s4 = await asyncio.start_server(lambda r, w: http_connect(r, w, True), "0.0.0.0", 10811)
    print("SOCKS5:10808  HTTP:10809  SOCKS5+auth:10810  HTTP+auth:10811  (user/pass = test/test)", flush=True)
    await asyncio.gather(s1.serve_forever(), s2.serve_forever(), s3.serve_forever(), s4.serve_forever())

try:
    asyncio.run(main())
except KeyboardInterrupt:
    sys.exit(0)
