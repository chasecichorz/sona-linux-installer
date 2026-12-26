# sona_fromwindows.py: installing Sona with the answers the Sona Linux
# Installer for Windows left behind, from Sona's big live disc.
#
# The Windows program makes a FAT32 partition labelled SONAWIN, puts the
# disc's files on it, writes the answers to its questions there
# (sona-answers.json, with its SHA-256 in sona-answers.sha256), and
# restarts into it. The live system starts from that partition, which
# stays mounted read-only at /iso (sona-from-windows.nix), and runs this as
# a system service, as root. It talks through Speech Dispatcher as the live
# user, beside Linda, and a small window (sona_fromwindows_window.py) shows
# the same sentences and takes Escape.
#
# Asking nothing, it:
#   1. Reads and checks the answers, and says what it is going to do.
#   2. Gives one last chance to stop: Escape within 30 seconds. Nothing
#      has been changed until then.
#   3. The disk:
#      "alongside" (next to Windows): two new partitions in the free space
#        Windows made: Sona's boot partition (XBOOTLDR, 1 GB, for the
#        kernels) and Sona itself. The boot menu goes on Windows' own EFI
#        partition, beside Windows Boot Manager, and offers both.
#      "replace": every partition on the disk goes except SONAWIN, which
#        the live system is running from, then a new EFI partition and
#        Sona. SONAWIN keeps a startup entry until Sona is installed, so
#        that if the install fails the computer starts this again rather
#        than nothing at all.
#   4. sona-nixos-install, as Calamares does on the same disc: the newest
#      Sona and the newest apps, or the disc's own when they can't be had.
#      What the disc has comes from SONAWIN, the rest from the internet, so
#      the network is set up first: a cable, or the Wi-Fi network carried
#      over from Windows. Without the internet it stops before anything is
#      changed.
#   5. Tidying up: the Wi-Fi network from Windows is set up for Sona, the
#      temporary startup entry and boot loader go, and the answers (which
#      may hold a Wi-Fi password) are overwritten. SONAWIN itself is still
#      in use, so the installed Sona removes it at its first start and
#      grows into its space (TIDY below).
#
# If anything fails before Sona is installed next to Windows, the disk is
# put back as Windows left it, so Windows starts as before and the Windows
# program can try again or undo.

import argparse
import hashlib
import json
import os
import re
import shlex
import shutil
import subprocess
import sys
import time

LABEL = "SONAWIN"
ISO = "/iso"
ANSWERS = "sona-answers.json"
ANSWERS_SUM = "sona-answers.sha256"
FORMAT = 1
# The boot loader the Windows program put on the EFI partition, and the
# name of its startup entry.
LOADER_DIR = "EFI/sona-installer"
ENTRY_LABEL = "Sona installer"

ESP_TYPE = "c12a7328-f81f-11d2-ba4b-00a0c93ec93b"
XBOOTLDR_TYPE = "bc13c2ff-59e6-4262-a352-b275fd6f7172"
BASIC_DATA_TYPE = "ebd0a0a2-b9e5-4433-87c0-68b6b72699c7"
LINUX_TYPE = "0fc63daf-8483-4772-8e79-3d69d8477de4"
# Names written into the partition table, so a second try finds what the
# first one made.
BOOT_NAME = "sona-boot"
ROOT_NAME = "sona-root"
ESP_NAME = "sona-efi"

BOOT_BYTES = 1024 ** 3          # Sona's boot partition next to Windows
ESP_BYTES = 1024 ** 3           # a new EFI partition when Windows goes
MIN_ROOT_BYTES = 30 * 1000 ** 3  # below this, the install can't fit
CANCEL_SECONDS = 30
STEP_SECONDS = 5                # how often the install is looked at
QUIET_SECONDS = 60              # the longest time without a word
STATE_VERSION = "26.11"

# What the window and this service share.
RUN = "/run/sona-from-windows"
SAID = RUN + "/said.txt"          # every sentence, one a line
STATE = RUN + "/state"            # waiting, countdown DEADLINE, working, done, failed, unchanged
CONTROL = RUN + "/control"        # the live user's: the window writes "answer" there
READY = CONTROL + "/window-ready"
ANSWER = CONTROL + "/answer"      # stop, go or stay
LOG = RUN + "/tools.log"          # what the tools said

# The first start of the installed Sona: the file it reads, and the lines
# in its configuration.nix that do it.
TIDY_FILE = "/var/lib/sona-from-windows/tidy"
TIDY_BEGIN = "  # ===== Installed from Windows: the first start (these lines take themselves out) ====="
TIDY_END = "  # ===== end of: Installed from Windows ====="

# Console keymap -> the desktop's layout and variant.
XKB = {"us": ("us", ""), "uk": ("gb", ""), "de": ("de", ""), "fr": ("fr", ""),
       "es": ("es", ""), "it": ("it", ""), "dvorak": ("us", "dvorak")}

opts = None     # the command line


class Bad(Exception):
    """Something is wrong with the answers or the disk, said in a sentence."""


# ---------- running commands ----------

def run(cmd, check=True, capture=False, quiet=True, **kw):
    """Run a command. What it prints goes to LOG, unless capture is set."""
    if capture:
        return subprocess.run(cmd, check=check, text=True,
                              stdout=subprocess.PIPE, stderr=subprocess.STDOUT, **kw)
    with open(LOG, "ab") as log:
        log.write(("\n$ " + " ".join(shlex.quote(c) for c in cmd) + "\n").encode())
        log.flush()
        return subprocess.run(cmd, check=check, stdout=log, stderr=subprocess.STDOUT, **kw)


def out(cmd, default=""):
    try:
        return subprocess.run(cmd, text=True, stdout=subprocess.PIPE,
                              stderr=subprocess.DEVNULL, check=True).stdout
    except (OSError, subprocess.CalledProcessError):
        return default


def last_lines(count=6):
    """The newest lines that the tools wrote (not those for this program)."""
    try:
        with open(LOG, errors="replace") as log:
            lines = [line.strip() for line in log if line.strip() and not line.startswith("SONA-")]
    except OSError:
        return []
    return [line[:200] for line in lines[-count:]]


def part(dev, n):
    """Partition n of a disk: /dev/sda -> /dev/sda1, /dev/nvme0n1 -> ...p1."""
    return f"{dev}p{n}" if dev[-1].isdigit() else f"{dev}{n}"


def write_file(path, text, mode=0o644):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w") as f:
        f.write(text)
    os.chmod(path, mode)


# ---------- talking ----------

def set_state(text):
    write_file(STATE, text + "\n")


def live_uid():
    try:
        return int(out(["id", "-u", opts.user]).strip())
    except ValueError:
        return None


def say(text=""):
    """Says a sentence, and shows it in the window."""
    print(text, flush=True)
    if not text:
        return
    with open(SAID, "a") as f:
        f.write(text + "\n")
    uid = live_uid()
    if uid is None or not os.path.exists(f"/run/user/{uid}"):
        return
    try:
        subprocess.run(["runuser", "-u", opts.user, "--", "env", f"XDG_RUNTIME_DIR=/run/user/{uid}",
                        "spd-say", "-w", "-P", "message", text],
                       timeout=90, check=False, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    except (OSError, subprocess.TimeoutExpired):
        pass


def answer():
    """What the window says the person chose: stop, go, stay or ""."""
    try:
        with open(ANSWER) as f:
            return f.read().strip()
    except OSError:
        return ""


def clear_answer():
    try:
        os.remove(ANSWER)
    except OSError:
        pass


def setup_run():
    os.makedirs(RUN, exist_ok=True)
    os.chmod(RUN, 0o755)
    for path in (SAID, LOG):
        write_file(path, "")
    os.makedirs(CONTROL, exist_ok=True)
    try:
        import pwd
        pw = pwd.getpwnam(opts.user)
        os.chown(CONTROL, pw.pw_uid, pw.pw_gid)
    except (KeyError, OSError):
        pass
    os.chmod(CONTROL, 0o755)
    set_state("waiting")


def wait_for_listener(seconds=240):
    """Until the window is open and speech can be heard, or a few minutes
    have gone by. The last chance to stop must not start before anyone
    can hear it."""
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        uid = live_uid()
        if os.path.exists(READY) and uid is not None and os.path.exists(f"/run/user/{uid}/bus"):
            # A moment for the login sound and the screen reader's own
            # first words: in a test, sentences said sooner were lost
            # under them.
            time.sleep(12)
            return True
        time.sleep(1)
    return False


# ---------- is this a start from Windows? ----------

def from_windows(cmdline=None):
    if cmdline is None:
        try:
            cmdline = open("/proc/cmdline").read()
        except OSError:
            return False
    return "sona.wininst=1" in cmdline.split()


# ---------- the answers ----------

USER_RE = re.compile(r"^[a-z_][a-z0-9_-]{0,31}$")
HOST_RE = re.compile(r"^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$")
GUID_RE = re.compile(r"^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$")
KEYMAP_RE = re.compile(r"^[a-z0-9_-]{2,20}$")
HASH_RE = re.compile(r"^\$6\$[^$\s:]{1,16}\$[./0-9A-Za-z]{86}$")
TZ_RE = re.compile(r"^[A-Za-z0-9_+-]+(/[A-Za-z0-9_+-]+)*$")
LOCALE_RE = re.compile(r"^[a-z]{2,3}_[A-Z]{2}\.UTF-8$")


def guid(text):
    """A GUID in one spelling: lower case, no braces."""
    return (text or "").strip().strip("{}").lower()


def read_answers(folder=ISO):
    path = os.path.join(folder, ANSWERS)
    try:
        raw = open(path, "rb").read()
    except OSError:
        raise Bad("The answers from Windows were not found.")
    try:
        want = open(os.path.join(folder, ANSWERS_SUM)).read().split()[0].lower()
    except (OSError, IndexError):
        raise Bad("The answers from Windows have no checksum with them.")
    if hashlib.sha256(raw).hexdigest() != want:
        raise Bad("The answers from Windows are damaged: their checksum does not match.")
    try:
        a = json.loads(raw.decode("utf-8-sig"))
    except ValueError:
        raise Bad("The answers from Windows can't be read.")
    return check_answers(a)


def check_answers(a):
    if not isinstance(a, dict) or a.get("format") != FORMAT:
        raise Bad("The answers come from a version of the Windows program this disc "
                  "does not know.")
    if a.get("mode") not in ("alongside", "replace"):
        raise Bad("The answers do not say whether Sona goes next to Windows or replaces it.")
    disk = a.get("disk") or {}
    if not GUID_RE.match(guid(disk.get("gpt_guid"))):
        raise Bad("The answers do not name the disk.")
    if a["mode"] == "alongside":
        region = a.get("free_region") or {}
        try:
            start, end = int(region["start_bytes"]), int(region["end_bytes"])
        except (KeyError, TypeError, ValueError):
            raise Bad("The answers do not say where the free space is.")
        if not 0 < start < end:
            raise Bad("The free space in the answers makes no sense.")
    user = a.get("username") or ""
    if not USER_RE.match(user) or user in ("root", "nixos"):
        raise Bad(f"The user name {user or '(none)'} can't be used.")
    pw = a.get("password_hash") or ""
    if not HASH_RE.match(pw):
        raise Bad("The password in the answers is not in a form Sona can use.")
    host = a.get("hostname") or ""
    if host and not HOST_RE.match(host):
        raise Bad(f"The computer name {host} can't be used.")
    if not host:
        a["hostname"] = "sona"
    keymap = a.get("keymap") or ""
    if not KEYMAP_RE.match(keymap):
        a["keymap"] = "us"
    tz = a.get("timezone") or ""
    if tz and (not TZ_RE.match(tz) or ".." in tz):
        a["timezone"] = ""
    if not LOCALE_RE.match(a.get("locale") or ""):
        a["locale"] = "en_US.UTF-8"
    # NixOS takes no colon in a full name, and no new line.
    full = a.get("full_name")
    a["full_name"] = " ".join(full.replace(":", " ").split()) if isinstance(full, str) else ""
    wifi = a.get("wifi")
    if wifi is not None and not (isinstance(wifi, dict) and isinstance(wifi.get("ssid"), str)
                                 and wifi.get("ssid")):
        a["wifi"] = None
    try:
        a["cancel_seconds"] = max(5, min(300, int(a.get("cancel_seconds") or CANCEL_SECONDS)))
    except (TypeError, ValueError):
        a["cancel_seconds"] = CANCEL_SECONDS
    return a


def describe(a, size_text=""):
    lines = []
    disk = a.get("disk") or {}
    name = disk.get("description") or "the disk Windows is on"
    if a["mode"] == "alongside":
        lines.append(f"Sona will be installed next to Windows, on {name}, in the "
                     f"{size_text or 'free'} space Windows made for it. Windows and "
                     "its files stay as they are.")
        lines.append("Afterwards, each time the computer starts, a boot menu beeps and "
                     "starts Sona after a few seconds. Windows is in that menu too.")
    else:
        lines.append(f"Sona will replace Windows. Everything on {name} will be erased.")
    lines.append(f"Your account will be called {a['username']}, with the password you "
                 "chose in Windows.")
    if a.get("timezone"):
        lines.append(f"Time zone: {a['timezone'].replace('_', ' ')}.")
    lines.append("Sona is installed from this partition. What is newer by now comes from "
                 "the internet, so the computer must be online.")
    return lines


# ---------- disks ----------

def table(dev):
    r = run(["sfdisk", "--json", dev], check=False, capture=True)
    try:
        t = json.loads(r.stdout or "")["partitiontable"]
    except (ValueError, KeyError):
        raise Bad(f"The partition table of {dev} can't be read.")
    if t.get("label") != "gpt":
        raise Bad(f"{dev} does not have a GPT partition table.")
    t.setdefault("sectorsize", 512)
    for p in t.get("partitions", []):
        p["type"] = guid(p.get("type"))
        p["uuid"] = guid(p.get("uuid"))
        m = re.search(r"(\d+)$", p.get("node", ""))
        p["number"] = int(m.group(1)) if m else 0
    return t


def find_disk(disk_guid):
    want = guid(disk_guid)
    listed = json.loads(out(["lsblk", "-dJ", "-o", "NAME,PTUUID,TYPE"]) or "{}")
    for d in listed.get("blockdevices") or []:
        if d.get("type") == "disk" and guid(d.get("ptuuid")) == want:
            return "/dev/" + d["name"]
    raise Bad("The disk Windows is on was not found.")


def sonawin_node():
    """The partition mounted at /iso: SONAWIN, which this system runs from."""
    node = out(["findmnt", "-n", "-o", "SOURCE", ISO]).strip()
    if not node.startswith("/dev/"):
        raise Bad("The installer's own partition is not mounted.")
    return os.path.realpath(node)


def part_by_node(t, node):
    for p in t["partitions"]:
        if os.path.realpath(p["node"]) == node or p["node"] == node:
            return p
    return None


def free_number(t):
    used = {p["number"] for p in t["partitions"]}
    for n in range(1, 129):
        if n not in used:
            return n
    raise Bad("The partition table is full.")


def mib(t):
    return (1024 * 1024) // t["sectorsize"]


def gap_ok(t, start, end):
    if start < t["firstlba"] or end > t["lastlba"] or start > end:
        return False
    for p in t["partitions"]:
        p_end = p["start"] + p["size"] - 1
        if not (end < p["start"] or start > p_end):
            return False
    return True


def plan_alongside(t, region, sonawin):
    """Where Sona's two partitions go, in sectors, inside the free space
    the Windows program made: [(name, type, start, end)]. Partitions of
    Sona's from an earlier try that did not finish count as free."""
    ss = t["sectorsize"]
    align = mib(t)
    start = -(-int(region["start_bytes"]) // ss)
    end = int(region["end_bytes"]) // ss - 1
    start = -(-start // align) * align
    if sonawin and sonawin["start"] - 1 < end:
        end = sonawin["start"] - 1
    others = dict(t, partitions=[p for p in t["partitions"]
                                 if p.get("name") not in (BOOT_NAME, ROOT_NAME)])
    if not gap_ok(others, start, end):
        raise Bad("The free space Windows made is no longer free.")
    boot_end = start + BOOT_BYTES // ss - 1
    root_start = boot_end + 1
    if (end - root_start + 1) * ss < MIN_ROOT_BYTES:
        raise Bad("The free space Windows made is too small for Sona.")
    return [(BOOT_NAME, XBOOTLDR_TYPE, start, boot_end),
            (ROOT_NAME, LINUX_TYPE, root_start, end)]


def plan_replace(t, sonawin):
    """Where the new EFI partition and Sona go when Windows is replaced:
    everything before SONAWIN, which is kept until the end."""
    align = mib(t)
    start = -(-t["firstlba"] // align) * align
    if start < align:
        start = align
    end = sonawin["start"] - 1
    esp_end = start + ESP_BYTES // t["sectorsize"] - 1
    if (end - esp_end) * t["sectorsize"] < MIN_ROOT_BYTES:
        raise Bad("There is too little room before the installer's own partition.")
    return [(ESP_NAME, ESP_TYPE, start, esp_end),
            (ROOT_NAME, LINUX_TYPE, esp_end + 1, end)]


def settle(dev, expect=()):
    """Tell the kernel about the new partition table. SONAWIN is mounted,
    so the disk is busy and can't be read again whole: partprobe and partx
    add, remove and resize the other partitions one by one."""
    run(["partprobe", dev], check=False)
    run(["partx", "-u", dev], check=False)
    run(["udevadm", "settle"], check=False)
    for _ in range(20):
        if all(os.path.exists(n) for n in expect):
            break
        time.sleep(0.5)
        run(["partx", "-a", dev], check=False)
        run(["udevadm", "settle"], check=False)
    missing = [n for n in expect if not os.path.exists(n)]
    if missing:
        raise Bad(f"The new partition {missing[0]} did not appear.")


def make_partitions(dev, plan):
    made = {}
    for name, type_guid, start, end in plan:
        t = table(dev)
        n = free_number(t)
        run(["sgdisk", f"-n{n}:{start}:{end}", f"-t{n}:{type_guid.upper()}", f"-c{n}:{name}", dev])
        made[name] = part(dev, n)
    settle(dev, made.values())
    return made


def delete_partitions(dev, numbers):
    for n in numbers:
        run(["sgdisk", f"-d{n}", dev])
    settle(dev)
    for n in numbers:
        # A partition the kernel still lists after its entry is gone.
        if os.path.exists(part(dev, n)):
            run(["partx", "-d", "--nr", str(n), dev], check=False)


def set_type(dev, number, type_guid):
    run(["sgdisk", f"-t{number}:{type_guid.upper()}", dev])


# ---------- startup entries ----------

def efi_entries():
    found = {}
    for line in out(["efibootmgr"]).splitlines():
        m = re.match(r"Boot([0-9A-Fa-f]{4})\*?\s+(.*?)(\t|\s{2,}|$)", line)
        if m:
            found[m.group(1).upper()] = m.group(2).strip()
    return found


def remove_entry(number):
    if number and re.match(r"^[0-9A-Fa-f]{4}$", number):
        run(["efibootmgr", "-q", "-b", number.upper(), "-B"], check=False)


def our_entries(a):
    entries = efi_entries()
    mine = {n for n, label in entries.items() if label == ENTRY_LABEL}
    told = (a.get("boot_entry") or "").upper()
    if told in entries and entries[told] == ENTRY_LABEL:
        mine.add(told)
    return sorted(mine)


# ---------- the new system's settings ----------

def nix_str(text):
    return text.replace("\\", "\\\\").replace('"', '\\"').replace("${", "\\${")


# Next to Windows: Windows' own EFI partition is often only 100 MB, too
# small for Sona's kernels, so only the boot menu goes there (/efi) and the
# kernels go on a partition of Sona's own (/boot, an XBOOTLDR partition,
# which the boot menu finds by itself). The boot menu offers Windows too.
BOOT_NEXT_TO_WINDOWS = (
    '  boot.loader.systemd-boot.enable = true;\n'
    '  boot.loader.efi.canTouchEfiVariables = true;\n'
    '  # Next to Windows: the boot menu is on Windows\' EFI partition (/efi),\n'
    '  # Sona\'s kernels on a partition of their own (/boot).\n'
    '  boot.loader.efi.efiSysMountPoint = "/efi";\n'
    '  boot.loader.systemd-boot.xbootldrMountPoint = "/boot";\n'
    '  boot.loader.systemd-boot.configurationLimit = 10;\n')
BOOT_ALONE = ('  boot.loader.systemd-boot.enable = true;\n'
              '  boot.loader.efi.canTouchEfiVariables = true;\n')

# The installed Sona's first start (see the top): SONAWIN is removed and
# the root partition grows into its space, while mounted (ext4 grows while
# in use). Shell, with no "${" in it: it stands in a Nix string.
TIDY_SCRIPT = r'''
set -u
. /var/lib/sona-from-windows/tidy
root=$(findmnt -n -o SOURCE /)
rootname=$(basename "$(readlink -f "$root")")
disk=/dev/$(lsblk -no PKNAME "$root" | head -n1)
rootnr=$(cat "/sys/class/block/$rootname/partition")
if [ "$(blkid -s PARTUUID -o value "$root")" != "$ROOT_PARTUUID" ]; then
  echo "This is not the partition Sona was installed on; nothing is changed."
  exit 0
fi
win=/dev/disk/by-partuuid/$SONAWIN_PARTUUID
if [ -e "$win" ] && [ "$(blkid -s LABEL -o value "$win")" = SONAWIN ] \
   && [ "$(blkid -s TYPE -o value "$win")" = vfat ] && ! findmnt -n -S "$win" >/dev/null; then
  winname=$(basename "$(readlink -f "$win")")
  winnr=$(cat "/sys/class/block/$winname/partition")
  mkdir -p /run/sona-tidy
  if mount -t vfat "$win" /run/sona-tidy; then
    [ -e /run/sona-tidy/sona-answers.json ] && shred -z -u /run/sona-tidy/sona-answers.json
    umount /run/sona-tidy
  fi
  wipefs -a "$win"
  sfdisk --no-reread --no-tell-kernel --delete "$disk" "$winnr"
  partx -d --nr "$winnr" "$disk" || true
  echo "The Sona Linux Installer's partition is removed."
fi
echo ', +' | sfdisk --no-reread --no-tell-kernel -N "$rootnr" "$disk"
partx -u --nr "$rootnr" "$disk" || true
resize2fs "$root"
echo "Sona's partition now has the space."
rm -f /var/lib/sona-from-windows/tidy
# (The [ ] keeps these two patterns from matching this line itself.)
sed -i '/# =====[ ]Installed from Windows: the first start/,/# =====[ ]end of: Installed from Windows =====/d' /etc/nixos/configuration.nix
'''


def tidy_block():
    return (TIDY_BEGIN + "\n"
            "  # The Sona Linux Installer's partition (SONAWIN) was in use while\n"
            "  # Sona was installed. At the first start it is removed and Sona's\n"
            "  # partition grows into its space; then these lines are taken out.\n"
            "  systemd.services.sona-from-windows-tidy = {\n"
            '    description = "Give the Sona Linux Installer\'s partition to Sona";\n'
            '    wantedBy = [ "multi-user.target" ];\n'
            '    unitConfig.ConditionPathExists = "' + TIDY_FILE + '";\n'
            '    serviceConfig.Type = "oneshot";\n'
            "    path = with pkgs; [ util-linux e2fsprogs coreutils gnused gnugrep ];\n"
            "    script = ''" + TIDY_SCRIPT.replace("''", "'''") + "    '';\n"
            "  };\n" + TIDY_END + "\n")


def hardware_lines():
    if not opts.hardware:
        return ""
    text = out(["python3", "-I", opts.hardware]).strip("\n")
    return "" if not text or "(nothing" in text else text


def hardware_json():
    if not opts.hardware:
        return ""
    found = out(["python3", "-I", opts.hardware, "--json"]).strip()
    try:
        return found if json.loads(found) else ""
    except ValueError:
        return ""


def config_text(a, boot, extras="", tidy=True):
    user = a["username"]
    layout, variant = XKB.get(a["keymap"], (None, None))
    xkb = ""
    if layout:
        xkb = f'  services.xserver.xkb.layout = "{layout}";\n'
        if variant:
            xkb += f'  services.xserver.xkb.variant = "{variant}";\n'
    tz = a.get("timezone") or "UTC"
    extras = ("\n" + extras + "\n") if extras else ""
    return f'''# configuration.nix: this computer's own settings, written when Sona was
# installed from Windows (the Sona Linux Installer). Sona itself comes from
# flake.nix.
{{ config, lib, pkgs, ... }}:
{{
  imports = [ ./hardware-configuration.nix ];

  # ===== Sona =====
  # Sona itself comes from github:sona-linux/Sona (see flake.nix), so
  # Update everything in Sona Manager brings new Sona features too.
{extras}
{boot}
  networking.hostName = "{nix_str(a["hostname"])}";
  time.timeZone = "{nix_str(tz)}";
  console.keyMap = "{nix_str(a["keymap"])}";
{xkb}
  i18n.defaultLocale = "{a["locale"]}";

  # Your account.
  users.users."{user}" = {{
    isNormalUser = true;
    description = "{nix_str(a["full_name"])}";
    extraGroups = [ "wheel" "networkmanager" "audio" "video" "brlapi" ];
    hashedPassword = "{nix_str(a["password_hash"])}";
  }};

  # Log in automatically, so Linda starts talking without a silent,
  # unreadable login screen.
  services.displayManager.autoLogin = {{
    enable = true;
    user = "{user}";
  }};

  nixpkgs.config.allowUnfree = true;

{tidy_block() if tidy else ""}
  system.stateVersion = "{STATE_VERSION}";
}}
'''


def wifi_connection(wifi):
    """A NetworkManager connection for the Wi-Fi network Windows was on."""
    ssid = wifi["ssid"].replace("\n", " ")
    lines = ["[connection]", f"id={ssid}", "type=wifi", "autoconnect=true", "",
             "[wifi]", "mode=infrastructure", f"ssid={ssid}", ""]
    if wifi.get("password"):
        lines += ["[wifi-security]", "key-mgmt=wpa-psk", f"psk={wifi['password']}", ""]
    lines += ["[ipv4]", "method=auto", "", "[ipv6]", "method=auto", ""]
    return "\n".join(lines)


def store_path(nar_hash):
    """Where a locked input's source is in the store (all are named "source")."""
    return out(["nix-store", "--print-fixed-path", "--recursive", "sha256", nar_hash, "source"]).strip()


def offline_lock(text, where=store_path, exists=os.path.exists):
    """The new computer's flake.lock, with every input that is on this disc
    locked to its copy here ("path"), keeping where it comes from
    ("original"). Nix 2.35 does not use a copy already in the store for an
    input locked to GitHub: it downloads it again, so with no internet the
    install stopped (seen in a test). Locked this way it needs nothing from
    the internet, and the first "Update everything" locks each input to
    GitHub again, as the copy of Sona itself already was (installer.nix)."""
    lock = json.loads(text)
    for name, node in lock.get("nodes", {}).items():
        locked = node.get("locked")
        if not locked or locked.get("type") == "path" or not locked.get("narHash"):
            continue
        path = where(locked["narHash"])
        if not path or not exists(path):
            continue
        new = {"type": "path", "path": path, "narHash": locked["narHash"]}
        for key in ("lastModified", "rev", "revCount"):
            if key in locked:
                new[key] = locked[key]
        node["locked"] = new
    return json.dumps(lock, indent=2) + "\n"


def write_config(a, mnt, boot):
    nixdir = os.path.join(mnt, "etc/nixos")
    run(["nixos-generate-config", "--root", mnt])
    write_file(os.path.join(nixdir, "configuration.nix"), config_text(a, boot, hardware_lines()))
    flake = open(os.path.join(opts.install_files, "flake.nix")).read()
    write_file(os.path.join(nixdir, "flake.nix"), flake.replace("@@username@@", a["username"]))
    lock = os.path.join(opts.install_files, "flake.lock")
    if os.path.exists(lock):
        write_file(os.path.join(nixdir, "flake.lock"), offline_lock(open(lock).read()))
    extra = hardware_json()
    if extra:
        write_file(os.path.join(nixdir, "sona-hardware.json"), extra + "\n")


# ---------- installing ----------

def online():
    """Whether the internet can be reached."""
    import socket
    try:
        socket.create_connection(("cache.nixos.org", 443), timeout=5).close()
        return True
    except OSError:
        return False


def has_device(kind):
    return kind in out(["nmcli", "-t", "-f", "TYPE", "device"]).split()


def wait_online(seconds):
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        if online():
            return True
        time.sleep(2)
    return online()


def connect(a):
    """Onto the internet: a cable, or the Wi-Fi network carried over from
    Windows. True when the internet can be reached."""
    if online():
        return True
    say("Waiting for the network.")
    # Started straight from Windows, a cable's address may still be on its way.
    if wait_online(30 if has_device("ethernet") else 4):
        return True
    wifi = a.get("wifi")
    if wifi and has_device("wifi"):
        ssid = wifi["ssid"]
        say(f"Connecting to the Wi-Fi network {ssid}, which Windows was using.")
        for attempt in range(3):
            run(["nmcli", "radio", "wifi", "on"], check=False)
            run(["nmcli", "device", "wifi", "rescan"], check=False)
            time.sleep(4)
            cmd = ["nmcli", "device", "wifi", "connect", ssid]
            if wifi.get("password"):
                cmd += ["password", wifi["password"]]
            # (Not through run(): the password must not go into the log.)
            r = subprocess.run(cmd, check=False, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            if r.returncode == 0 and wait_online(20):
                say("Connected.")
                return True
            run(["nmcli", "connection", "delete", "id", ssid], check=False)
        say(f"Sona could not connect to {ssid}.")
    say("This computer is not on the internet. Plug in a network cable now; Sona waits "
        "two minutes for it.")
    return wait_online(120)


def closure_bytes():
    try:
        return int(out(["nix", "path-info", "-S", "/run/current-system"]).split()[-1])
    except (ValueError, IndexError):
        return 0


def used_bytes(path):
    try:
        st = os.statvfs(path)
        return (st.f_blocks - st.f_bfree) * st.f_frsize
    except OSError:
        return 0


def install_command(mnt, is_online):
    # sona-nixos-install (installer/sona-nixos-install.py in Sona) is
    # nixos-install with the newest Sona and the newest apps, or with the
    # disc's when they can't be had, and with Nix's messages for programs it
    # says how far it is. Older discs don't have it.
    newest = shutil.which("sona-nixos-install")
    cmd = [newest or "nixos-install", *(["--log-format", "internal-json"] if newest else []),
           "--no-root-passwd", "--root", mnt,
           "--option", "build-dir", "/nix/var/nix/builds",
           "--option", "connect-timeout", "5"]
    if not newest and not is_online:
        # The disc's own Sona: only this system's store (which nixos-install
        # calls "auto") is asked for the parts. Otherwise Nix would ask the
        # internet about each part first. Never for the newest Sona: its
        # parts are not on the disc, and when the internet is back a moment
        # later, Nix would build all of them from their sources.
        cmd += ["--option", "substituters", "auto?trusted=1"]
    return cmd + ["--flake", mnt + "/etc/nixos#sona"]


def install(mnt):
    say("Installing Sona. This takes from ten minutes to half an hour, longer on a slow "
        "connection. How far it is will be said as it goes.")
    cmd = install_command(mnt, online())
    total = closure_bytes()
    base = used_bytes(mnt)
    told = 0
    done = None         # how far it is, from 0 to 1, when the installer says so
    with open(LOG, "ab") as log, open(LOG, "rb") as written:
        log.write(("\n$ " + " ".join(cmd) + "\n").encode())
        log.flush()
        written.seek(0, os.SEEK_END)
        rest = b""
        proc = subprocess.Popen(cmd, stdin=subprocess.DEVNULL, stdout=log, stderr=subprocess.STDOUT)
        start = last = time.monotonic()
        while True:
            # Asked before its last words are read, so that none is missed.
            ended = proc.poll() is not None
            *lines, rest = (rest + written.read()).split(b"\n")
            for line in lines:
                if line.startswith(b"SONA-SAY: "):
                    say(line[10:].decode(errors="replace").strip())
                    last = time.monotonic()
                elif re.fullmatch(rb"SONA-DONE [01]\.\d+\s*", line):
                    done = float(line[10:])
                elif line.strip() == b"SONA-AGAIN":
                    # The newest Sona could not be installed; now the
                    # disc's is, from the beginning.
                    done, told = 0.0, 0
            if ended:
                break
            if done is None:
                # An older disc: by what is on the new disk already.
                percent = int(100 * (used_bytes(mnt) - base) / total) if total else 0
            else:
                percent = int(100 * done)
            tenth = min(99, percent) // 10
            now = time.monotonic()
            if tenth > told:
                told, last = tenth, now
                say(f"Installing Sona, {tenth * 10} percent.")
            elif now - last >= QUIET_SECONDS:
                last = now
                minutes = int(now - start) // 60
                say(f"Still working. {minutes} {'minute' if minutes == 1 else 'minutes'} so far"
                    + (f", {told * 10} percent done." if told else "."))
            try:
                proc.wait(timeout=STEP_SECONDS)
            except subprocess.TimeoutExpired:
                pass
    return proc.returncode == 0


# ---------- the steps ----------

def countdown(seconds):
    """The last chance to stop. True to carry on."""
    clear_answer()
    deadline = time.time() + seconds
    set_state(f"countdown {int(deadline)}")
    say(f"Nothing on this computer has been changed yet. To stop, press Escape within "
        f"{seconds} seconds. To start now, press Enter.")
    told = {20, 10, 5}
    while True:
        choice = answer()
        if choice == "stop":
            return False
        if choice == "go":
            say("Starting.")
            return True
        left = deadline - time.time()
        if left <= 0:
            say("Starting.")
            return True
        rounded = int(left + 0.5)
        if rounded in told:
            told.discard(rounded)
            say(f"{rounded} seconds.")
        time.sleep(0.2)


def wait_or_stay(seconds):
    """seconds to wait, unless the window says go (now) or stay. True to restart."""
    clear_answer()
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        choice = answer()
        if choice == "stay":
            return False
        if choice == "go":
            return True
        time.sleep(0.2)
    return True


def stop_unchanged(why):
    set_state("unchanged")
    say(why)
    say("Nothing on this computer was changed. When the computer restarts, Windows starts "
        "as before, and the Sona Linux Installer in Windows can try again or take its "
        "partition away. The computer restarts in 30 seconds, or press Enter now. To stay "
        "here in the live Sona desktop, press Escape.")
    if wait_or_stay(30):
        run(["systemctl", "reboot"], check=False)
    else:
        set_state("stayed")
        say("Staying here. Windows starts again at the next restart.")
    sys.exit(1)


DONE = {"made": [], "sonawin_type": None}


def load_modules():
    """The live system runs from memory and FAT: ext4 is not loaded yet, and
    mount does not always load it by itself for a file system made a
    moment ago (seen in a test: "wrong fs type")."""
    run(["modprobe", "-a", "ext4", "vfat", "nls_cp437", "nls_iso8859_1"], check=False)


def unmount_others(dev, keep):
    """Anything on the disk the live system mounted by itself, except
    SONAWIN, is unmounted before the disk is changed."""
    listed = json.loads(out(["lsblk", "-J", "-o", "PATH,MOUNTPOINTS,TYPE", dev]) or "{}")

    def walk(items):
        for d in items or []:
            if d.get("type") == "part" and os.path.realpath(d["path"]) != keep:
                for m in d.get("mountpoints") or []:
                    if m:
                        run(["umount", m], check=False)
            walk(d.get("children"))
    walk(listed.get("blockdevices"))
    run(["swapoff", "-a"], check=False)


def prepare_alongside(a, dev, win):
    say("Making Sona's partitions in the space Windows made. Windows' own partitions are "
        "not touched.")
    try:
        t = table(dev)
        sonawin = part_by_node(t, win)
        esps = [p for p in t["partitions"] if p["type"] == ESP_TYPE]
        if len(esps) != 1:
            raise Bad("Windows' EFI partition was not found on this disk." if not esps else
                      "This disk has more than one EFI partition, so Sona can't tell which "
                      "one Windows uses.")
        told = guid((a.get("esp") or {}).get("guid"))
        if told and esps[0]["uuid"] != told:
            raise Bad("Windows' EFI partition is not the one the Windows program saw.")
        old = [p["number"] for p in t["partitions"] if p.get("name") in (BOOT_NAME, ROOT_NAME)]
        plan = plan_alongside(t, a["free_region"], sonawin)
    except Bad as e:
        stop_unchanged(str(e))
    set_state("working")
    try:
        load_modules()
        unmount_others(dev, win)
        if old:
            delete_partitions(dev, old)
        # SONAWIN stops being a boot partition, so that the new boot menu
        # finds only Sona's own (it is put back if the install fails).
        if sonawin:
            set_type(dev, sonawin["number"], BASIC_DATA_TYPE)
            DONE["sonawin_type"] = sonawin["number"]
        made = make_partitions(dev, plan)
        DONE["made"] = [BOOT_NAME, ROOT_NAME]
        bootp, rootp = made[BOOT_NAME], made[ROOT_NAME]
        run(["wipefs", "-a", bootp], check=False)
        run(["wipefs", "-a", rootp], check=False)
        run(["mkfs.fat", "-F", "32", "-n", "SONABOOT", bootp])
        run(["mkfs.ext4", "-F", "-L", "sona", rootp])
        run(["mount", "-t", "ext4", rootp, "/mnt"])
        run(["mkdir", "-p", "/mnt/boot", "/mnt/efi"])
        run(["mount", "-t", "vfat", "-o", "umask=0077", bootp, "/mnt/boot"])
        run(["mount", "-t", "vfat", "-o", "umask=0077", esps[0]["node"], "/mnt/efi"])
    except (subprocess.CalledProcessError, Bad, OSError):
        failed(a, dev, "The disk could not be prepared.")
    return rootp


def prepare_replace(a, dev, win):
    try:
        t = table(dev)
        sonawin = part_by_node(t, win)
        if not sonawin:
            raise Bad("The installer's own partition was not found.")
        plan = plan_replace(t, sonawin)
    except Bad as e:
        stop_unchanged(str(e))
    set_state("working")
    say("Erasing Windows and everything else on this disk.")
    try:
        run(["umount", "-R", "/mnt"], check=False)
        load_modules()
        unmount_others(dev, win)
        doomed = [p for p in t["partitions"] if p["number"] != sonawin["number"]]
        for p in doomed:
            run(["wipefs", "-a", p["node"]], check=False)
        delete_partitions(dev, [p["number"] for p in doomed])
        made = make_partitions(dev, plan)
        espp, rootp = made[ESP_NAME], made[ROOT_NAME]
        run(["wipefs", "-a", rootp], check=False)
        run(["mkfs.fat", "-F", "32", "-n", "BOOT", espp])
        run(["mkfs.ext4", "-F", "-L", "sona", rootp])
        run(["mount", "-t", "ext4", rootp, "/mnt"])
        run(["mkdir", "-p", "/mnt/boot"])
        run(["mount", "-t", "vfat", "-o", "umask=0077", espp, "/mnt/boot"])
        keep_a_way_back(a, dev, espp)
    except (subprocess.CalledProcessError, Bad, OSError):
        failed(a, dev, "The disk could not be prepared.")
    return rootp


def keep_a_way_back(a, dev, espp):
    """Windows' EFI partition, and the installer's boot loader on it, are
    gone. Until Sona is installed, the new EFI partition gets the same boot
    loader and a startup entry, so that a restart before the end starts
    this again."""
    if not os.path.exists(opts.loader):
        return
    run(["mkdir", "-p", "/mnt/boot/" + LOADER_DIR])
    run(["cp", opts.loader, f"/mnt/boot/{LOADER_DIR}/BOOTX64.EFI"])
    for number in our_entries(a):
        remove_entry(number)
    m = re.search(r"(\d+)$", espp)
    run(["efibootmgr", "-q", "-c", "-d", dev, "-p", m.group(1), "-L", ENTRY_LABEL,
         "-l", "\\" + LOADER_DIR.replace("/", "\\") + "\\BOOTX64.EFI"], check=False)


def give_up(why, lines):
    set_state("failed")
    say(why + " The installer has stopped.")
    if lines:
        print("The last messages were:\n  " + "\n  ".join(lines), flush=True)
        with open(SAID, "a") as f:
            f.write("The last messages from the tools were:\n" + "\n".join(lines) + "\n")
    say(f"Everything the tools said is in the file {LOG}.")
    sys.exit(1)


def failed(a, dev, why):
    lines = last_lines()        # the reason, before the tools below write more
    run(["umount", "-R", "/mnt"], check=False)
    if a["mode"] == "alongside":
        try:
            t = table(dev)
            ours = [p["number"] for p in t["partitions"] if p.get("name") in (BOOT_NAME, ROOT_NAME)]
            if ours:
                delete_partitions(dev, ours)
            if DONE["sonawin_type"]:
                set_type(dev, DONE["sonawin_type"], XBOOTLDR_TYPE)
                settle(dev)
            why += (" The disk was put back as Windows left it, so Windows starts as before "
                    "when the computer restarts. The Sona Linux Installer in Windows can try "
                    "again, or take its partition away.")
        except (Bad, subprocess.CalledProcessError, OSError):
            why += " The new partitions could not all be removed again."
    else:
        why += (" Windows has already been erased. When the computer restarts, this "
                "installer starts again and tries once more.")
    give_up(why, lines)


def partuuid(node):
    return guid(out(["blkid", "-s", "PARTUUID", "-o", "value", node]).strip())


def finish(a, dev, rootp, win):
    say("Tidying up.")
    if a.get("wifi"):
        path = "/mnt/etc/NetworkManager/system-connections/sona-from-windows.nmconnection"
        write_file(path, wifi_connection(a["wifi"]), 0o600)
    write_file("/mnt" + TIDY_FILE,
               f"SONAWIN_PARTUUID={partuuid(win)}\nROOT_PARTUUID={partuuid(rootp)}\n", 0o600)
    esp_mount = "/mnt/efi" if a["mode"] == "alongside" else "/mnt/boot"
    run(["rm", "-rf", f"{esp_mount}/{LOADER_DIR}"], check=False)
    for number in our_entries(a):
        remove_entry(number)
    if a["mode"] == "replace":
        # Windows' own startup entry points at an EFI partition that is gone.
        old_esp = guid((a.get("esp") or {}).get("guid"))
        for line in out(["efibootmgr"]).splitlines():
            m = re.match(r"Boot([0-9A-Fa-f]{4})\*?\s+Windows Boot Manager\b", line)
            if m and old_esp and old_esp in line.lower():
                remove_entry(m.group(1))
        # SONAWIN stops being a boot partition, so that Sona's boot menu
        # doesn't offer the installer until the first start removes it.
        t = table(dev)
        sonawin = part_by_node(t, win)
        if sonawin:
            set_type(dev, sonawin["number"], BASIC_DATA_TYPE)
    # The answers may hold the Wi-Fi password: overwritten now, while
    # SONAWIN is still in use for the store.
    run(["mount", "-o", "remount,rw", ISO], check=False)
    run(["shred", "-z", "-u", os.path.join(ISO, ANSWERS)], check=False)
    run(["mount", "-o", "remount,ro", ISO], check=False)
    run(["sync"], check=False)
    run(["umount", "-R", "/mnt"], check=False)


def main():
    global opts
    p = argparse.ArgumentParser()
    p.add_argument("--user", default="nixos")
    p.add_argument("--install-files", default="/run/current-system/sw/share/sona-install")
    p.add_argument("--loader", default="")
    p.add_argument("--hardware", default="")
    p.add_argument("--config-only", metavar="ANSWERS",
                   help="print the configuration.nix for these answers, and stop (tests)")
    opts = p.parse_args()
    if opts.config_only:
        a = check_answers(json.load(open(opts.config_only)))
        boot = BOOT_NEXT_TO_WINDOWS if a["mode"] == "alongside" else BOOT_ALONE
        print(config_text(a, boot))
        return 0
    if not from_windows():
        print("Not started from Windows (no sona.wininst=1): nothing to do.")
        return 0
    setup_run()
    heard = wait_for_listener()
    say("This is Sona, started by the Sona Linux Installer for Windows.")
    if not heard:
        say("The installer's window did not open, so Escape can't be read. To stop, switch "
            "the computer off within the next minute.")
    try:
        a = read_answers()
        dev = find_disk(a["disk"]["gpt_guid"])
        win = sonawin_node()
    except Bad as e:
        stop_unchanged(str(e))
    size_text = ""
    if a["mode"] == "alongside":
        r = a["free_region"]
        size_text = f"{(int(r['end_bytes']) - int(r['start_bytes'])) // 1000 ** 3} gigabyte"
    for line in describe(a, size_text):
        say(line)
    if not connect(a):
        stop_unchanged("Sona can't be installed without the internet.")
    say("The internet is reachable.")
    if not countdown(a["cancel_seconds"] if heard else max(60, a["cancel_seconds"])):
        stop_unchanged("Stopped, as you asked.")

    if a["mode"] == "alongside":
        rootp = prepare_alongside(a, dev, win)
        boot = BOOT_NEXT_TO_WINDOWS
    else:
        rootp = prepare_replace(a, dev, win)
        boot = BOOT_ALONE
    try:
        say("Looking at this computer's hardware, and writing Sona's settings.")
        write_config(a, "/mnt", boot)
    except (OSError, subprocess.CalledProcessError):
        failed(a, dev, "The settings for the new system could not be written.")
    if not install("/mnt"):
        failed(a, dev, "Sona could not be installed.")
    finish(a, dev, rootp, win)
    set_state("done")
    if a["mode"] == "alongside":
        say("Sona is installed next to Windows. When the computer starts, the boot menu "
            "beeps and starts Sona after a few seconds. To start Windows, press W or the "
            "Down arrow when you hear the beep, then Enter. In Sona, Control+Alt+Delete "
            "has Restart into Windows too.")
    else:
        say("Sona is installed, and Windows is gone.")
    say("At its first start, Sona takes over the installer's partition too. The computer "
        "restarts in 15 seconds, or press Enter now. To stay here, press Escape.")
    if wait_or_stay(15):
        run(["systemctl", "reboot"], check=False)
    else:
        set_state("stayed")
        say("Staying here. Restart the computer to start Sona.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
