"""پروکسی تست محلی: SOCKS5 روی 10808 و HTTP CONNECT روی 10809 — برای آزمایش NetSanj"""
import asyncio, struct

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

async def socks5(cr, cw):
    try:
        head = await cr.readexactly(2)
        n = head[1]
        await cr.readexactly(n)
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

async def http_connect(cr, cw):
    try:
        line = await cr.readline()
        while True:
            h = await cr.readline()
            if h in (b"\r\n", b"\n", b""):
                break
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
    s1 = await asyncio.start_server(socks5, "0.0.0.0", 10808)
    s2 = await asyncio.start_server(http_connect, "0.0.0.0", 10809)
    print("SOCKS5:10808 HTTP:10809 ready", flush=True)
    await asyncio.gather(s1.serve_forever(), s2.serve_forever())

asyncio.run(main())
