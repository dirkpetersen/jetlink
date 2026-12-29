"""
Work branch only. jetlink-server on Windows as the tray app starts it
(--usb --dial 169.254.60.1), against the comma's client on that address, which
the loopback interface has for the test: 400 KB messages at 20 Hz, a restart of
the comma's end, and the address going away in the middle of a session.
"""
import socket
import subprocess
import sys
import tempfile
import threading
import time
from pathlib import Path

import tests.windows_sockets  # noqa: F401
from jetlink import protocol as P
from jetlink.client import JetlinkClient
from jetlink.transport.tcp import TcpTransport

HOST, PORT = '169.254.60.1', 5599
INTERFACE = 'Loopback Pseudo-Interface 1'


def address(verb):
  args = ['netsh', 'interface', 'ipv4', verb, 'address', INTERFACE, HOST] + (['255.255.0.0'] if verb == 'add' else [])
  subprocess.run(args, check=True)
  end = time.monotonic() + 30
  while verb == 'add':
    try:
      with socket.socket() as s:
        s.bind((HOST, 0))
      return
    except OSError:
      assert time.monotonic() < end, 'the address never came up'
      time.sleep(0.1)


def join(srv, since, what):
  srv.settimeout(60)
  client = JetlinkClient.open_socket(srv.accept()[0], name='modeld')
  client.hello()
  print(f'{what}: a session after {time.monotonic() - since:.2f} s', flush=True)
  return client


def bench(client, n=200):
  payload, times = bytes(409_600), []
  for i in range(n):
    seq = client._next_seq()
    t = time.perf_counter()
    client.t.send(999, seq, (payload,))  # no such message: the server reads it whole and answers with an error
    reply = client.t.recv(5.0)
    times.append((time.perf_counter() - t) * 1e3)
    assert reply.msg_type == P.Msg.ERROR and reply.seq == seq, reply
    time.sleep(0.05)
  times.sort()
  print(f'409600 bytes and the answer, {n} times at 20 Hz: p50 {times[n // 2]:.2f} ms, p99 {times[int(n * .99)]:.2f} ms, max {times[-1]:.2f} ms', flush=True)


log = Path(tempfile.mkdtemp()) / 'server.log'
with open(log, 'wb') as out:
  server = subprocess.Popen([sys.argv[1], 'serve', '--backend', 'ort', '--device', 'cpu', '--usb', '--dial', HOST,
                             '--cache', str(log.parent / 'cache')], stdout=out, stderr=subprocess.STDOUT)
try:
  time.sleep(20)
  unreachable = log.read_text(errors='replace')
  print(unreachable, flush=True)
  assert 1 <= unreachable.count('cannot reach') <= 3
  start = time.monotonic()
  address('add')
  srv = TcpTransport.listen(HOST, PORT)
  client = join(srv, start, 'the address came')
  bench(client)
  start = time.monotonic()
  client.close()
  client = join(srv, start, 'the comma closed')
  threading.Timer(3, lambda: address('delete')).start()
  try:
    while True:
      client.ping(2.0)
      time.sleep(0.05)
  except Exception as e:
    print(f'the address went: {e!r}', flush=True)
  time.sleep(15)
  text = log.read_text(errors='replace')
  assert text.count('client disconnected') == 2, text
  start = time.monotonic()
  srv.close()
  address('add')
  srv = TcpTransport.listen(HOST, PORT)
  join(srv, start, 'the address came back').ping()
finally:
  server.kill()
  print(''.join(line for line in log.open(errors='replace') if 'unknown_message' not in line))
