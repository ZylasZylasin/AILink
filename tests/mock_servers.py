"""Local mock servers for AILink tests: target HTTP server, HTTP proxy, SOCKS5 proxy, dead endpoint."""
import socket
import sys
import threading
import time
from urllib.parse import urlparse

TARGET_PORT = int(sys.argv[1]) if len(sys.argv) > 1 else 18200
PROXY_PORT = int(sys.argv[2]) if len(sys.argv) > 2 else 18201
SOCKS_PORT = int(sys.argv[3]) if len(sys.argv) > 3 else 18202
DEAD_PORT = int(sys.argv[4]) if len(sys.argv) > 4 else 18203


def pipe(a, b):
    try:
        while True:
            d = a.recv(65536)
            if not d:
                break
            b.sendall(d)
    except Exception:
        pass
    finally:
        try:
            b.shutdown(socket.SHUT_WR)
        except Exception:
            pass
        try:
            a.close()
        except Exception:
            pass


def handle_target(conn):
    try:
        conn.settimeout(10)
        data = b''
        while b'\r\n\r\n' not in data:
            c = conn.recv(4096)
            if not c:
                return
            data += c
        head, rest = data.split(b'\r\n\r\n', 1)
        lines = head.decode('utf-8', 'ignore').split('\r\n')
        first = lines[0]
        parts = first.split(' ')
        method = parts[0] if parts else 'GET'
        path = parts[1] if len(parts) > 1 else '/'
        headers = {}
        for ln in lines[1:]:
            if ':' in ln:
                k, v = ln.split(':', 1)
                headers[k.strip().lower()] = v.strip()
        clen = int(headers.get('content-length', '0') or '0')
        body_in = rest
        while len(body_in) < clen:
            c = conn.recv(4096)
            if not c:
                break
            body_in += c
        if method == 'POST' and path.startswith('/echo'):
            payload = {'method': method, 'body': body_in[:clen].decode('utf-8', 'ignore'),
                       'x-test': headers.get('x-test', ''), 'cookie': headers.get('cookie', ''),
                       'content-type': headers.get('content-type', '')}
            import json
            body = json.dumps(payload).encode('utf-8')
            ctype = 'application/json'
            extra = ''
        elif method in ('PUT', 'POST') and path.startswith('/upload'):
            body = ('{"ok":true,"len":%d}' % clen).encode('utf-8')
            ctype = 'application/json'
            extra = ''
        elif path.startswith('/setcookie'):
            body = b'{"cookie":"set"}'
            ctype = 'application/json'
            extra = 'Set-Cookie: sid=abc123; Path=/; HttpOnly\r\nSet-Cookie: theme=dark; Path=/\r\n'
        elif path.startswith('/cookie'):
            import json
            body = json.dumps({'cookie': headers.get('cookie', '')}).encode('utf-8')
            ctype = 'application/json'
            extra = ''
        elif path.startswith('/ip'):
            body = b'{"ip":"203.0.113.10"}'
            ctype = 'application/json'
            extra = ''
        elif path.startswith('/big'):
            body = b'A' * (1024 * 1024)
            ctype = 'application/octet-stream'
            extra = 'Accept-Ranges: bytes\r\n'
        else:
            body = b'{"msg":"hello from mock target"}'
            ctype = 'application/json'
            extra = ''
        status = b'200 OK'
        if path.startswith('/big') and 'range' in headers:
            try:
                rr = headers['range'].replace('bytes=', '').split('-')
                start = int(rr[0] or '0')
                end = int(rr[1]) if len(rr) > 1 and rr[1] else len(body) - 1
                end = min(end, len(body) - 1)
                seg = body[start:end + 1]
                status = b'206 Partial Content'
                extra = ('Accept-Ranges: bytes\r\nContent-Range: bytes %d-%d/%d\r\n' % (start, end, len(body)))
                body = seg
            except Exception:
                pass
        hdr = (b'HTTP/1.1 ' + status + b'\r\nContent-Type: ' + ctype.encode()
               + b'\r\nContent-Length: ' + str(len(body)).encode() + b'\r\n'
               + extra.encode() + b'Connection: close\r\n\r\n')
        if method == 'HEAD':
            conn.sendall(hdr)
        else:
            conn.sendall(hdr + body)
    except Exception:
        pass
    finally:
        try:
            conn.close()
        except Exception:
            pass


def handle_proxy(conn):
    try:
        conn.settimeout(15)
        data = b''
        while b'\r\n\r\n' not in data:
            c = conn.recv(4096)
            if not c:
                return
            data += c
        head = data.split(b'\r\n\r\n')[0].decode('utf-8', 'ignore')
        lines = head.split('\r\n')
        parts = lines[0].split(' ')
        if parts[0] == 'CONNECT':
            host, port = parts[1].rsplit(':', 1)
            up = socket.create_connection((host, int(port)), timeout=5)
            conn.sendall(b'HTTP/1.1 200 Connection Established\r\n\r\n')
            threading.Thread(target=pipe, args=(conn, up), daemon=True).start()
            pipe(up, conn)
        else:
            u = urlparse(parts[1])
            host = u.hostname
            port = u.port or 80
            up = socket.create_connection((host, port), timeout=5)
            path = u.path or '/'
            if u.query:
                path += '?' + u.query
            req = parts[0] + ' ' + path + ' ' + parts[2] + '\r\n'
            for l in lines[1:]:
                if l.lower().startswith('proxy-'):
                    continue
                req += l + '\r\n'
            req += 'Connection: close\r\n\r\n'
            up.sendall(req.encode())
            threading.Thread(target=pipe, args=(conn, up), daemon=True).start()
            pipe(up, conn)
    except Exception:
        try:
            conn.close()
        except Exception:
            pass


def recv_exact(conn, n):
    buf = b''
    while len(buf) < n:
        c = conn.recv(n - len(buf))
        if not c:
            raise IOError('eof')
        buf += c
    return buf


def handle_socks(conn):
    try:
        conn.settimeout(15)
        d = recv_exact(conn, 2)
        n = d[1]
        methods = recv_exact(conn, n)
        if 2 in methods:
            conn.sendall(b'\x05\x02')
            v = recv_exact(conn, 2)
            ul = v[1]
            recv_exact(conn, ul)
            pl = recv_exact(conn, 1)[0]
            recv_exact(conn, pl)
            conn.sendall(b'\x01\x00')
        else:
            conn.sendall(b'\x05\x00')
        req = recv_exact(conn, 4)
        atyp = req[3]
        if atyp == 1:
            host = socket.inet_ntoa(recv_exact(conn, 4))
        elif atyp == 3:
            l = recv_exact(conn, 1)[0]
            host = recv_exact(conn, l).decode()
        else:
            host = socket.inet_ntop(socket.AF_INET6, recv_exact(conn, 16))
        port = int.from_bytes(recv_exact(conn, 2), 'big')
        up = socket.create_connection((host, port), timeout=5)
        conn.sendall(b'\x05\x00\x00\x01\x00\x00\x00\x00\x00\x00')
        threading.Thread(target=pipe, args=(conn, up), daemon=True).start()
        pipe(up, conn)
    except Exception:
        try:
            conn.close()
        except Exception:
            pass


def handle_dead(conn):
    try:
        conn.close()
    except Exception:
        pass


def serve(port, handler):
    s = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    s.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    s.bind(('127.0.0.1', port))
    s.listen(64)
    while True:
        c, _ = s.accept()
        threading.Thread(target=handler, args=(c,), daemon=True).start()


def main():
    for port, h in ((TARGET_PORT, handle_target), (PROXY_PORT, handle_proxy), (SOCKS_PORT, handle_socks), (DEAD_PORT, handle_dead)):
        threading.Thread(target=serve, args=(port, h), daemon=True).start()
    print('READY', TARGET_PORT, PROXY_PORT, SOCKS_PORT, DEAD_PORT, flush=True)
    while True:
        time.sleep(3600)


if __name__ == '__main__':
    main()
