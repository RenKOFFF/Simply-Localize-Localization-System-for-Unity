"""Run a Windows verification process on a private desktop, preserving its exit code."""

import argparse
import ctypes as c
from ctypes import wintypes as w
from pathlib import Path
import subprocess
import sys
from time import monotonic
import uuid


class StartupInfo(c.Structure):
    _fields_ = [
        ("cb", w.DWORD), ("reserved", w.LPWSTR), ("desktop", w.LPWSTR), ("title", w.LPWSTR),
        ("x", w.DWORD), ("y", w.DWORD), ("width", w.DWORD), ("height", w.DWORD),
        ("columns", w.DWORD), ("rows", w.DWORD), ("fill", w.DWORD), ("flags", w.DWORD),
        ("show", w.WORD), ("reserved_size", w.WORD), ("reserved_data", c.c_void_p),
        ("stdin", w.HANDLE), ("stdout", w.HANDLE), ("stderr", w.HANDLE),
    ]


class ProcessInfo(c.Structure):
    _fields_ = [("process", w.HANDLE), ("thread", w.HANDLE), ("pid", w.DWORD), ("tid", w.DWORD)]


def api(dll, name, result, *args):
    fn = getattr(dll, name)
    fn.restype, fn.argtypes = result, args
    return fn


def checked(value):
    if not value:
        raise c.WinError(c.get_last_error())
    return value


user = c.WinDLL("user32", use_last_error=True)
kernel = c.WinDLL("kernel32", use_last_error=True)
create_desktop = api(user, "CreateDesktopW", w.HANDLE, w.LPCWSTR, w.LPCWSTR, c.c_void_p, w.DWORD, w.DWORD, c.c_void_p)
close_desktop = api(user, "CloseDesktop", w.BOOL, w.HANDLE)
input_desktop = api(user, "OpenInputDesktop", w.HANDLE, w.DWORD, w.BOOL, w.DWORD)
thread_desktop = api(user, "GetThreadDesktop", w.HANDLE, w.DWORD)
thread_id = api(kernel, "GetCurrentThreadId", w.DWORD)
get_info = api(user, "GetUserObjectInformationW", w.BOOL, w.HANDLE, c.c_int, c.c_void_p, w.DWORD, c.POINTER(w.DWORD))
create_process = api(kernel, "CreateProcessW", w.BOOL, w.LPCWSTR, w.LPWSTR, c.c_void_p, c.c_void_p,
                     w.BOOL, w.DWORD, c.c_void_p, w.LPCWSTR, c.POINTER(StartupInfo), c.POINTER(ProcessInfo))
close_handle = api(kernel, "CloseHandle", w.BOOL, w.HANDLE)
wait = api(kernel, "WaitForSingleObject", w.DWORD, w.HANDLE, w.DWORD)
exit_code = api(kernel, "GetExitCodeProcess", w.BOOL, w.HANDLE, c.POINTER(w.DWORD))
terminate = api(kernel, "TerminateProcess", w.BOOL, w.HANDLE, w.UINT)


def desktop_name(handle):
    name = c.create_unicode_buffer(256)
    checked(get_info(handle, 2, name, c.sizeof(name), c.byref(w.DWORD())))  # UOI_NAME
    return name.value


def verify_desktop(expected):
    # This subprocess must verify its own desktop before creating any window.
    actual = desktop_name(checked(thread_desktop(thread_id())))
    active = checked(input_desktop(0, False, 1))  # DESKTOP_READOBJECTS
    try:
        if actual != expected or actual == desktop_name(active):
            raise RuntimeError("The test desktop is not isolated.")
    finally:
        close_desktop(active)
    create_window = api(user, "CreateWindowExW", w.HWND, w.DWORD, w.LPCWSTR, w.LPCWSTR, w.DWORD,
                        c.c_int, c.c_int, c.c_int, c.c_int, w.HWND, w.HANDLE, w.HANDLE, c.c_void_p)
    destroy_window = api(user, "DestroyWindow", w.BOOL, w.HWND)
    window = checked(create_window(0, "STATIC", "Isolation probe", 0, 0, 0, 1, 1, None, None, None, None))
    checked(destroy_window(window))


def run_on(desktop, arguments, timeout):
    startup = StartupInfo()
    startup.cb, startup.desktop = c.sizeof(startup), desktop
    process = ProcessInfo()
    command = c.create_unicode_buffer(subprocess.list2cmdline(arguments))
    checked(create_process(arguments[0], command, None, None, False, subprocess.CREATE_NO_WINDOW,
                           None, None, c.byref(startup), c.byref(process)))
    close_handle(process.thread)
    try:
        deadline = monotonic() + timeout
        while True:
            status = wait(process.process, 250)
            if status == 0:
                code = w.DWORD()
                checked(exit_code(process.process, c.byref(code)))
                return code.value
            if status != 0x102:  # WAIT_TIMEOUT
                raise c.WinError(c.get_last_error())
            if monotonic() >= deadline:
                raise TimeoutError(f"{arguments[0]} exceeded {timeout} seconds")
    except BaseException:
        terminate(process.process, 1)
        raise
    finally:
        close_handle(process.process)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--timeout", type=int, default=1200, metavar="SECONDS")
    parser.add_argument("executable", type=lambda p: str(Path(p).resolve(strict=True)))
    parser.add_argument("arguments", nargs=argparse.REMAINDER)
    args = parser.parse_args()
    if args.timeout <= 0:
        parser.error("--timeout must be positive")
    name = "SimplyLocalizeTests-" + uuid.uuid4().hex
    # DESKTOP_CREATEWINDOW | DESKTOP_READOBJECTS
    desktop = checked(create_desktop(name, None, None, 0, 0x0002 | 0x0001, None))
    try:
        probe = [sys.executable, str(Path(__file__).resolve()), "--probe", name]
        if run_on(name, probe, 15) != 0:
            raise RuntimeError("Desktop verification failed. Test process was not started.")
        print(f"Verified private desktop {name}", flush=True)
        return run_on(name, [args.executable, *args.arguments], args.timeout)
    finally:
        close_desktop(desktop)


if __name__ == "__main__":
    if len(sys.argv) == 3 and sys.argv[1] == "--probe":
        verify_desktop(sys.argv[2])
    else:
        sys.exit(main())
