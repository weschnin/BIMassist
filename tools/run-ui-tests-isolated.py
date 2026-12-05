"""Run BIMassist builds/STA tests on a private unswitched Win32 desktop.

Usage (from repo root): python tools/run-ui-tests-isolated.py full
Or specify one or more test project names, e.g. UiKitTests UiKitComponentTests.
No test package is required. Native Windows Python and dotnet are required.
"""
import ctypes as c
from ctypes import wintypes as w
import hashlib
import os
from pathlib import Path
import subprocess as sp
import sys
import uuid

if sys.platform != 'win32':
    raise SystemExit('This runner requires native Windows; it never falls back to the active desktop.')

u = c.WinDLL('user32', use_last_error=True)
k = c.WinDLL('kernel32', use_last_error=True)

def bind(lib, name, result, *args):
    fn = getattr(lib, name)
    fn.restype = result
    fn.argtypes = args
    return fn

class Startup(c.Structure):
    _fields_ = [('cb', w.DWORD), ('reserved', w.LPWSTR), ('desktop', w.LPWSTR), ('title', w.LPWSTR)] + [(n, w.DWORD) for n in ('x', 'y', 'xs', 'ys', 'xc', 'yc', 'fill', 'flags')] + [('show', w.WORD), ('reserved2size', w.WORD), ('reserved2', c.c_void_p)] + [(n, w.HANDLE) for n in ('stdin', 'stdout', 'stderr')]

class Process(c.Structure):
    _fields_ = [(n, w.HANDLE) for n in ('process', 'thread')] + [(n, w.DWORD) for n in ('pid', 'tid')]

create_desktop = bind(u, 'CreateDesktopW', w.HANDLE, w.LPCWSTR, w.LPCWSTR, c.c_void_p, w.DWORD, w.DWORD, c.c_void_p)
close_desktop = bind(u, 'CloseDesktop', w.BOOL, w.HANDLE)
get_desktop = bind(u, 'GetThreadDesktop', w.HANDLE, w.DWORD)
get_station = bind(u, 'GetProcessWindowStation', w.HANDLE)
get_object = bind(u, 'GetUserObjectInformationW', w.BOOL, w.HANDLE, c.c_int, c.c_void_p, w.DWORD, c.POINTER(w.DWORD))
get_tid = bind(k, 'GetCurrentThreadId', w.DWORD)
create_process = bind(k, 'CreateProcessW', w.BOOL, w.LPCWSTR, w.LPWSTR, c.c_void_p, c.c_void_p, w.BOOL, w.DWORD, c.c_void_p, w.LPCWSTR, c.POINTER(Startup), c.POINTER(Process))
wait = bind(k, 'WaitForSingleObject', w.DWORD, w.HANDLE, w.DWORD)
get_exit = bind(k, 'GetExitCodeProcess', w.BOOL, w.HANDLE, c.POINTER(w.DWORD))
close_handle = bind(k, 'CloseHandle', w.BOOL, w.HANDLE)
terminate = bind(k, 'TerminateProcess', w.BOOL, w.HANDLE, w.UINT)

def checked(result):
    if not result:
        raise c.WinError(c.get_last_error())
    return result

def name(handle):
    buf = c.create_unicode_buffer(256)
    size = w.DWORD()
    checked(get_object(checked(handle), 2, buf, c.sizeof(buf), c.byref(size)))
    return buf.value

def current_desktop():
    return name(get_desktop(get_tid()))

def run(root, out, desktop, modes):
    with (out / 'status.log').open('w', encoding='utf-8', buffering=1) as status:
        def log(text):
            print(text, file=status, flush=True)
        log('desktop=' + current_desktop())
        if current_desktop() != desktop:
            raise RuntimeError('Test desktop not isolated; no test started.')
        settings_root = Path(os.environ['LOCALAPPDATA']) / 'BIMassist'
        protected = {settings_root / 'ava-workspace.json', settings_root / 'ava-parameter-choices.json'}
        for key in ('BIMASSIST_AVA_WORKSPACE_SETTINGS', 'BIMASSIST_AVA_PARAMETER_CHOICES'):
            if os.environ.get(key):
                protected.add(Path(os.environ[key]).resolve())
        def digest():
            return {str(path): hashlib.sha256(path.read_bytes()).hexdigest() if path.exists() else 'absent'
                    for path in protected}
        before = digest()
        env = os.environ.copy()
        env.update({key: str(out) for key in ('TMPDIR', 'TMP', 'TEMP')})
        args = ['-c', 'Release', '-p:DeployToRevit=false', '-v:q']
        projects = sorted(root.glob('tests/*Tests/*.csproj'))
        full = modes == ['full']
        if full:
            assert len(projects) >= 38, len(projects)
        else:
            names = set(modes)
            projects = [p for p in projects if p.stem in names]
            assert len(projects) == len(names), (names, projects)
        commands = [('production-build', ['dotnet', 'build', 'BIMassist.csproj', *args, '-p:UseRevitApiDoubles=false'])] if full else []
        commands += [(p.stem, ['dotnet', 'run', '--project', str(p), *args]) for p in projects]
        if full:
            commands += [
                ('ApiCompile', ['dotnet', 'build', 'tests/AvaQuantitySettingsTests/ApiCompile/AvaQuantitySettingsApiCompile.csproj', *args]),
                ('Net8Smoke', ['dotnet', 'run', '--project', 'tests/RuntimeCompatibilityTests/Net8Smoke/Net8Smoke.csproj', *args]),
                ('Net8ProductionSmoke', ['dotnet', 'run', '--project', 'tests/RuntimeCompatibilityTests/Net8Smoke/Net8Smoke.csproj', *args, '-p:UseProductionAssembly=true', '--', str(root / 'bin/Release/net8.0-windows/BIMassist.dll')]),
            ]
        errors = []
        for tag, argv in commands:
            env['BIMASSIST_AVA_WORKSPACE_SETTINGS'] = str(out / f'{tag}-workspace.json')
            env['BIMASSIST_AVA_PARAMETER_CHOICES'] = str(out / f'{tag}-parameters.json')
            with (out / f'{tag}.log').open('wb') as output:
                try:
                    rc = sp.run(argv, cwd=root, env=env, stdin=sp.DEVNULL, stdout=output, stderr=sp.STDOUT, timeout=300, creationflags=sp.CREATE_NO_WINDOW).returncode
                except sp.TimeoutExpired:
                    rc = 'timeout'
            log(f'{tag}: {rc}')
            if rc != 0:
                errors.append(tag)
        same = before == digest()
        log(f'projects={len(projects)} completed={len(commands)} failed={errors} user_settings_unchanged={same}')
        return 0 if not errors and same else 1

if not sys.argv[1:]:
    raise SystemExit('Specify full or one or more test project names.')
if sys.argv[1] == '--child':
    sys.exit(run(Path(sys.argv[2]), Path(sys.argv[3]), sys.argv[4], sys.argv[5:]))

root = Path(__file__).resolve().parents[1]
if not (root / 'BIMassist.csproj').is_file():
    raise SystemExit('Cannot locate BIMassist.csproj relative to the runner.')
modes = sys.argv[1:]
scratch = Path(os.environ['LOCALAPPDATA']) / 'hermes' / 'cache' / 'scratch'
scratch.mkdir(parents=True, exist_ok=True)
out = scratch / f'bimassist-ui-{modes[0]}-{uuid.uuid4().hex[:8]}'
out.mkdir()
label = 'BIMassistQA_' + uuid.uuid4().hex
print('logs=' + str(out), flush=True)
active = current_desktop()
handle = checked(create_desktop(label, None, None, 0, 0x01ff, None))
try:
    assert name(handle) == label and label != active
    full_desktop = name(get_station()) + '\\' + label
    info = Startup(cb=c.sizeof(Startup), desktop=full_desktop)
    proc = Process()
    argv = [sys.executable, __file__, '--child', str(root), str(out), label, *modes]
    cmd = c.create_unicode_buffer(sp.list2cmdline(argv))
    checked(create_process(sys.executable, cmd, None, None, False, sp.CREATE_NO_WINDOW, None, str(root), c.byref(info), c.byref(proc)))
    try:
        if wait(proc.process, 1_800_000) != 0:
            terminate(proc.process, 2)
            raise RuntimeError('Isolated test runner did not complete.')
        code = w.DWORD()
        checked(get_exit(proc.process, c.byref(code)))
        status = out / 'status.log'
        if status.exists():
            print(status.read_text(encoding='utf-8'), end='')
        print(f'caller_desktop_unchanged={current_desktop() == active}')
        sys.exit(code.value)
    finally:
        close_handle(proc.thread)
        close_handle(proc.process)
finally:
    close_desktop(handle)