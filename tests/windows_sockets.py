"""
Copyright (c) 2026-, Zeph Leggett.

This file is part of jetlink and is licensed under the MIT License.
See the LICENSE file in the root directory for more details.

A pytest plugin (-p tests.windows_sockets) for the comma's client on Windows,
whose Python sockets have no sendmsg: the same bytes, joined and sent at once.
"""
import socket


def _sendmsg(sock, buffers, ancdata=(), flags=0, address=None):
  assert not ancdata
  data = b''.join(buffers)
  return sock.send(data, flags) if address is None else sock.sendto(data, flags, address)


if not hasattr(socket.socket, 'sendmsg'):
  socket.socket.sendmsg = _sendmsg
