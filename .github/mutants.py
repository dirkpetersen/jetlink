import os, re, subprocess, sys
S = 'JetlinkKit/Sources/JetlinkServer/'
G, V, R = S + 'WinusbGadget.swift', S + 'Server.swift', S + 'ReadRing.swift'
M = {
  'none': (G, '', ''),
  'close does not wait for a write': (G, 'while active > 0 { condition.wait() }', ''),
  'closed twice': (G, '    self.link = nil\n', ''),
  'a listing error is no comma': (G, '.isEmpty) != true', '.isEmpty) == false'),
  'no driver is not said': (G, 'guard link.service.lowercased() == "winusb"', 'guard true'),
  'the link does not say why': (V, '        setWaiting(why)\n', ''),
  'the old trouble stays': (V, '      if currentLink.state == .waiting {\n        setWaiting(Server.usbWaiting)\n      }\n', ''),
  'busy loop on a failed open': (V, '        setWaiting(why)\n        Thread.sleep(forTimeInterval: quiet <= Server.usbQuickRetries ? Server.usbPoll : Server.usbQuietRetry)\n', '        setWaiting(why)\n'),
  'unplugged is not said': (V, '        setWaiting(Server.usbWaiting)\n        // A comma', '        // A comma'),
  'a short packet passes': (R, 'case .data where count > 0 && count < ReadRing.slotSize:', 'case .data where false:'),
}
env = dict(os.environ, LD_LIBRARY_PATH=os.environ['ORT'] + '/lib')
bad = []
for name, (path, old, new) in M.items():
  text = open(path).read()
  assert not old or text.count(old) == 1, (name, text.count(old))
  open(path, 'w').write(text.replace(old, new) if old else text)
  flags = ['--package-path', 'JetlinkKit', '-Xcc', '-I' + os.environ['ORT'] + '/include']
  build = subprocess.run(['swift', 'build', '--build-tests', *flags], capture_output=True, text=True)
  if build.returncode:
    print(name, 'does not build', build.stdout[-3000:])
    bad.append(name)
  else:
    try:
      t = subprocess.run(['swift', 'test', '--skip-build', '--filter', 'WinusbGadgetTests', *flags], capture_output=True, text=True, env=env, timeout=240)
      out, failed = t.stdout + t.stderr, t.returncode != 0
    except subprocess.TimeoutExpired:
      out, failed = 'timed out', True
    print('===', 'FAILED' if failed else 'passed', name, *re.findall(r'recorded an issue at (\S+)', out), flush=True)
    if failed == (name == 'none'):
      bad.append(name)
      print(out[-3000:])
  open(path, 'w').write(text)
sys.exit(f'wrong: {bad}' if bad else 0)
