# Tests of Sona's side that need no disk and no Windows:
#     python3 -I nixos/test_fromwindows.py nixos
# The answers are checked as the Windows program writes them, the disk
# plans are worked out on made-up partition tables, and the
# configuration.nix written for the new computer must be Nix that parses,
# with a first-start script that is shell that parses.

import contextlib
import copy
import sys as _sys
_sys.dont_write_bytecode = True
import importlib.util
import io
import json
import os
import subprocess
import sys
import tempfile
import types

folder = sys.argv[1] if len(sys.argv) > 1 else os.path.dirname(os.path.abspath(__file__))
spec = importlib.util.spec_from_file_location("sfw", os.path.join(folder, "sona_fromwindows.py"))
sfw = importlib.util.module_from_spec(spec)
spec.loader.exec_module(sfw)

passed = failed = 0


def check(name, ok, detail=""):
    global passed, failed
    if ok:
        passed += 1
        print(f"ok    {name}")
    else:
        failed += 1
        print(f"FAIL  {name} {detail}")


def raises(fn):
    try:
        fn()
    except sfw.Bad:
        return True
    return False


GOOD = {
    "format": 1, "mode": "alongside",
    "disk": {"gpt_guid": "{0A1B2C3D-0000-1111-2222-333344445555}", "description": "the 128 GB NVMe disk"},
    "free_region": {"start_bytes": 80 * 10 ** 9, "end_bytes": 140 * 10 ** 9},
    "esp": {"guid": "11111111-2222-3333-4444-555555555555"},
    "username": "pat", "full_name": 'Pat "P" O\'Brien ${x}',
    "password_hash": "$6$abcdefgh$" + "a" * 86,
    "hostname": "pats-pc", "keymap": "uk", "timezone": "Europe/London", "locale": "en_GB.UTF-8",
    "wifi": {"ssid": "Home", "password": "secret pass"},
    "cancel_seconds": 30,
}

a = sfw.check_answers(copy.deepcopy(GOOD))
check("good answers are accepted", a["username"] == "pat")
for key, value in [("format", 2), ("mode", "both"), ("username", "root"), ("username", ""),
                   ("password_hash", "plain"), ("hostname", "Bad Name")]:
    bad = copy.deepcopy(GOOD)
    bad[key] = value
    check(f"answers with {key}={value!r} are refused", raises(lambda: sfw.check_answers(bad)))
bad = copy.deepcopy(GOOD)
bad["free_region"] = {"start_bytes": 5, "end_bytes": 1}
check("a free region that makes no sense is refused", raises(lambda: sfw.check_answers(bad)))
odd = copy.deepcopy(GOOD)
odd.update(keymap="../x", timezone="../../etc/passwd", locale="C", hostname="", cancel_seconds=9999)
odd = sfw.check_answers(odd)
check("odd extras fall back to safe values",
      (odd["keymap"], odd["timezone"], odd["locale"], odd["hostname"], odd["cancel_seconds"])
      == ("us", "", "en_US.UTF-8", "sona", 300), repr(odd))
for typed, taken in ("Family: Smith", "Family Smith"), (" Ann\n\tLee ", "Ann Lee"), (":", ""), (None, ""):
    odd = copy.deepcopy(GOOD)
    odd["full_name"] = typed
    check(f"the full name {typed!r} is written as NixOS takes it", sfw.check_answers(odd)["full_name"] == taken)

# The checksum file.
with tempfile.TemporaryDirectory() as d:
    raw = json.dumps(GOOD).encode()
    open(os.path.join(d, sfw.ANSWERS), "wb").write(raw)
    import hashlib
    open(os.path.join(d, sfw.ANSWERS_SUM), "w").write(hashlib.sha256(raw).hexdigest() + "  sona-answers.json\n")
    check("answers with a matching checksum are read", sfw.read_answers(d)["username"] == "pat")
    open(os.path.join(d, sfw.ANSWERS), "wb").write(raw + b" ")
    check("changed answers are refused", raises(lambda: sfw.read_answers(d)))

# Disk plans, on a 256 GB disk of 512-byte sectors laid out as Windows
# and the Windows program leave it.
S = 512
G = 10 ** 9
MiB = 2048


def p(n, start, size, typ, name=""):
    return {"node": f"/dev/nvme0n1p{n}", "number": n, "start": start, "size": size, "type": typ, "name": name}


T = {"sectorsize": S, "firstlba": 34, "lastlba": 500118158, "partitions": [
    p(1, MiB, 100 * MiB, sfw.ESP_TYPE),
    p(2, 101 * MiB, 8 * MiB, "e3c9e316-0b5c-4db8-817d-f92df00215ae"),
    p(3, 109 * MiB, 80 * G // S - 109 * MiB, sfw.BASIC_DATA_TYPE),
    p(4, 140 * G // S, 9 * 1024 * MiB, sfw.XBOOTLDR_TYPE),
    p(5, 140 * G // S + 9 * 1024 * MiB, 1024 * MiB, "de94bba4-06d1-4d40-a16a-bfd50179d6ac"),
]}
sonawin = T["partitions"][3]
plan = sfw.plan_alongside(T, GOOD["free_region"], sonawin)
check("next to Windows: boot then root", [x[0] for x in plan] == [sfw.BOOT_NAME, sfw.ROOT_NAME])
check("next to Windows: lined up to a mebibyte", plan[0][2] % MiB == 0)
check("next to Windows: root ends where SONAWIN starts", plan[1][3] == sonawin["start"] - 1)
check("next to Windows: inside the free space", plan[0][2] * S >= 80 * G)
small = copy.deepcopy(GOOD["free_region"])
small["start_bytes"] = 120 * G
check("too little room is refused", raises(lambda: sfw.plan_alongside(T, small, sonawin)))
taken = copy.deepcopy(T)
taken["partitions"].append(p(6, 100 * G // S, 1024 * MiB, sfw.LINUX_TYPE, "someone-elses"))
check("space someone else uses is refused", raises(lambda: sfw.plan_alongside(taken, GOOD["free_region"], sonawin)))
again = copy.deepcopy(T)
again["partitions"].append(p(6, 80 * G // S, 1024 * MiB, sfw.XBOOTLDR_TYPE, sfw.BOOT_NAME))
check("an earlier try's partitions count as free", len(sfw.plan_alongside(again, GOOD["free_region"], sonawin)) == 2)

rplan = sfw.plan_replace(T, sonawin)
check("replacing: EFI then root", [x[0] for x in rplan] == [sfw.ESP_NAME, sfw.ROOT_NAME])
check("replacing: starts at 1 MiB", rplan[0][2] == MiB)
check("replacing: root ends where SONAWIN starts", rplan[1][3] == sonawin["start"] - 1)

# What goes into the new computer.
text = sfw.config_text(a, sfw.BOOT_NEXT_TO_WINDOWS, "  # extra lines\n  hardware.foo = true;")
with tempfile.TemporaryDirectory() as d:
    path = os.path.join(d, "configuration.nix")
    open(path, "w").write(text)
    env = dict(os.environ, NIX_STATE_DIR=d, NIX_STORE_DIR=os.path.join(d, "store"),
               NIX_LOG_DIR=d, HOME=d)
    r = subprocess.run(["nix-instantiate", "--parse", path], capture_output=True, text=True, env=env)
    check("configuration.nix parses as Nix", r.returncode == 0, r.stderr[-400:])
    script_lines = text.split("script = ''", 1)[1].split("    '';", 1)[0]
    r = subprocess.run(["bash", "-n"], input=script_lines.replace("'''", "''"), capture_output=True, text=True)
    check("the first-start script is shell that parses", r.returncode == 0, r.stderr)
check("no '${' in the first-start script", "${" not in sfw.TIDY_SCRIPT)
check("the full name is quoted safely", '\\"P\\"' in text and "\\${x}" in text)
check("the layout comes from the keymap", 'xkb.layout = "gb"' in text)
check("the first start lines are marked", sfw.TIDY_BEGIN in text and sfw.TIDY_END in text)
# The first start takes those lines out again with sed; what is left must
# still be a configuration.
with tempfile.TemporaryDirectory() as d:
    path = os.path.join(d, "configuration.nix")
    open(path, "w").write(text)
    sed = sfw.TIDY_SCRIPT.strip().splitlines()[-1].replace("/etc/nixos/configuration.nix", path)
    subprocess.run(["sh", "-c", sed], check=True)
    left = open(path).read()
    check("the first start takes its lines out", "sona-from-windows-tidy" not in left and "system.stateVersion" in left)
    env = dict(os.environ, NIX_STATE_DIR=d, NIX_STORE_DIR=os.path.join(d, "store"), NIX_LOG_DIR=d, HOME=d)
    r = subprocess.run(["nix-instantiate", "--parse", path], capture_output=True, text=True, env=env)
    check("and what is left parses", r.returncode == 0, r.stderr[-400:])

w = sfw.wifi_connection({"ssid": "Home", "password": "secret pass"})
check("Wi-Fi from Windows becomes a NetworkManager connection", "ssid=Home" in w and "psk=secret pass" in w)
w = sfw.wifi_connection({"ssid": "Cafe", "password": ""})
check("an open Wi-Fi network has no password section", "wifi-security" not in w)

def options(cmd):
    return [cmd[i + 1:i + 3] for i, w in enumerate(cmd) if w == "--option"]


for net in (True, False):
    cmd = sfw.install_command("/mnt", net)
    check(f"nixos-install's options are whole pairs (online={net})",
          all(len(p) == 2 and not p[0].startswith("-") and not p[1].startswith("--") for p in options(cmd))
          and cmd[-2:] == ["--flake", "/mnt/etc/nixos#sona"], repr(cmd))

# The install itself, with a stand-in for Sona's own sona-nixos-install that
# fails with the newest Sona and begins again with the disc's.
STAND_IN = f"""#!{sys.executable}
import os, sys, time
def tell(line, wait=0.0):
    print(line, flush=True)
    time.sleep(wait)
if os.environ["TELLS"] == "yes":
    tell("SONA-SAY: A newer Sona is out.")
    tell("copying path '/nix/store/x' from SONA-SAY: this is not for anyone's ears")
    tell("building SONA-DONE 0.9 or SONA-DONE much")
    tell("SONA-DONE 0.120", 0.2)
    tell("SONA-DONE 0.450", 1)
    tell("SONA-SAY: The newest could not be installed.", 0.2)
    tell("SONA-AGAIN", 0.2)
    tell("SONA-DONE 0.051", 0.2)
    tell("SONA-DONE 0.200", 0.2)
    tell("SONA-SAY: Last words.")
else:
    tell("copying path '/nix/store/x'")
    with open(os.environ["FILLED"] + ".new", "w") as f:
        f.write("333")
    os.replace(f.name, os.environ["FILLED"])
    time.sleep(0.4)
sys.exit(int(os.environ["ENDS"]))
"""
with tempfile.TemporaryDirectory() as d:
    path_before = os.environ["PATH"]
    os.environ["PATH"] = d
    cmd = sfw.install_command("/mnt", True)
    check("a disc without sona-nixos-install uses nixos-install, as before",
          cmd[:3] == ["nixos-install", "--no-root-passwd", "--root"] and "--log-format" not in cmd, repr(cmd))
    own_store = ["substituters", "auto?trusted=1"]
    check("which asks only the disc's own store when there is no internet",
          own_store not in options(cmd) and own_store in options(sfw.install_command("/mnt", False)))
    tool, filled = os.path.join(d, "sona-nixos-install"), os.path.join(d, "filled")
    with open(tool, "w") as f:
        f.write(STAND_IN)
    os.chmod(tool, 0o755)
    cmd = sfw.install_command("/mnt", True)
    check("a disc that has it uses it, and asks it how far it is",
          cmd[:3] == [tool, "--log-format", "internal-json"] and cmd[-2:] == ["--flake", "/mnt/etc/nixos#sona"], repr(cmd))
    check("and never keeps it from the internet, where the newest Sona is", sfw.install_command("/mnt", False) == cmd)
    os.environ["PATH"] = path_before
    real = {name: getattr(sfw, name) for name in
            ("LOG", "say", "online", "closure_bytes", "used_bytes", "install_command", "STEP_SECONDS", "QUIET_SECONDS")}
    said, results = [], []
    sfw.LOG, sfw.STEP_SECONDS, sfw.QUIET_SECONDS = os.path.join(d, "log"), 0.02, 0.4
    sfw.say, sfw.online, sfw.closure_bytes = said.append, lambda: True, lambda: 1000
    sfw.used_bytes = lambda mnt: int(open(filled).read())
    sfw.install_command = lambda mnt, net: [tool]
    for tells, ends in (("yes", "0"), ("yes", "1"), ("no", "0")):
        said.clear()
        with open(filled, "w") as f:
            f.write("0")
        os.environ |= {"FILLED": filled, "ENDS": ends, "TELLS": tells}
        results.append((sfw.install("/mnt"), said[1:]))
    with open(sfw.LOG) as f:
        log = f.read()
    for name, value in real.items():
        setattr(sfw, name, value)
check("an install that works, and one that doesn't, are told apart", [r[0] for r in results] == [True, False, True], results)
check("while nothing happens, it says that it still works",
      results[0][1].count("Still working. 0 minutes so far, 40 percent done.") in (1, 2), results[0][1])
check("what sona-nixos-install has to say is said, and the percentages begin again when it does",
      [t for t in results[0][1] if not t.startswith("Still")] == [
          "A newer Sona is out.", "Installing Sona, 10 percent.", "Installing Sona, 40 percent.",
          "The newest could not be installed.", "Installing Sona, 20 percent.", "Last words."], results[0][1])
check("on an older disc, how far it is goes by what is on the new disk",
      [t for t in results[2][1] if not t.startswith("Still")] == ["Installing Sona, 30 percent."], results[2][1])
check("everything it printed is in the log", log.count("copying path") == 3 and log.count("SONA-AGAIN") == 2)

# A failed installation next to Windows: the tools that put the disk back
# write more into the log, and the reason has to be shown all the same.
with tempfile.TemporaryDirectory() as d:
    real = {name: getattr(sfw, name) for name in ("LOG", "SAID", "STATE", "say", "table", "out", "subprocess")}
    ran, sfw.say = [], lambda text="": None

    def stand_in(cmd, stdout=None, **how):
        ran.append(cmd[0])
        stdout.write(b"The operation has completed successfully.\n" * 9)
        stdout.flush()
        return subprocess.CompletedProcess(cmd, 0)
    sfw.LOG, sfw.SAID, sfw.STATE = (os.path.join(d, name) for name in ("log", "said", "state"))
    sfw.table = lambda dev: {"partitions": [{"number": 5, "name": sfw.BOOT_NAME}, {"number": 6, "name": sfw.ROOT_NAME}]}
    sfw.subprocess = types.SimpleNamespace(run=stand_in, STDOUT=subprocess.STDOUT,
                                           CalledProcessError=subprocess.CalledProcessError)
    with open(sfw.LOG, "w") as f:
        f.write("SONA-DONE 0.311\nerror: writing to file: No space left on device\nSONA-DONE 0.312\n" + "SONA-SAY: x\n" * 6)
    try:
        with contextlib.redirect_stdout(io.StringIO()):
            sfw.failed({"mode": "alongside"}, "/dev/none", "Sona could not be installed.")
        ended = None
    except SystemExit as end:
        ended = end.code
    with open(sfw.SAID) as f:
        shown = f.read()
    for name, value in real.items():
        setattr(sfw, name, value)
check("when it fails, the disk is put back and the reason is shown, not what put it back",
      ended == 1 and "sgdisk" in ran and "error: writing to file: No space left on device" in shown
      and "operation" not in shown and "SONA-" not in shown, (ended, ran, shown))

LOCK = {"version": 7, "root": "root", "nodes": {
    "root": {"inputs": {"sona": "sona"}},
    "sona": {"locked": {"type": "path", "path": "/nix/store/aaa-source", "narHash": "sha256-A"},
             "original": {"type": "github", "owner": "sona-linux", "repo": "Sona"}, "inputs": {"nixpkgs": "nixpkgs"}},
    "nixpkgs": {"locked": {"type": "github", "owner": "NixOS", "repo": "nixpkgs", "rev": "dd3c", "lastModified": 5,
                           "narHash": "sha256-N"}, "original": {"type": "github", "owner": "NixOS", "repo": "nixpkgs"}},
    "gone": {"locked": {"type": "github", "owner": "x", "repo": "y", "rev": "1", "narHash": "sha256-G"},
             "original": {"type": "github", "owner": "x", "repo": "y"}},
}}
new = json.loads(sfw.offline_lock(json.dumps(LOCK), where=lambda h: "/nix/store/" + h[7:] + "-source",
                                  exists=lambda p: "N-" in p))
check("an input on the disc is locked to its copy there",
      new["nodes"]["nixpkgs"]["locked"] == {"type": "path", "path": "/nix/store/N-source", "narHash": "sha256-N",
                                            "lastModified": 5, "rev": "dd3c"}, repr(new["nodes"]["nixpkgs"]))
check("and still says it comes from GitHub", new["nodes"]["nixpkgs"]["original"]["type"] == "github")
check("an input not on the disc is left as it was", new["nodes"]["gone"] == LOCK["nodes"]["gone"])
check("Sona itself, already a copy, is left as it was", new["nodes"]["sona"] == LOCK["nodes"]["sona"])
check("started from Windows is noticed", sfw.from_windows("init=/x sona.wininst=1 quiet"))
check("an ordinary start is not", not sfw.from_windows("init=/x quiet"))

print(f"\n{passed} passed, {failed} failed")
sys.exit(1 if failed else 0)
