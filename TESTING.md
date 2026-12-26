# How the Sona Linux Installer was tested

All on a Linux computer, in hidden QEMU virtual machines (no window, no
sound out: speech was recorded and read back as text with whisper).
Nothing ran on a real Windows computer, and nothing touched a real disk.
The test tools are kept outside this repository, in the Sona maintainer's
notes (`windows-installer-test`, with `PROGRESS-big-disc.txt`).

## December 8, 2026: the big install disc

The program now installs from Sona's big install disc (about 8 GB) instead
of the network installer, which Sona no longer makes. Sona's side moved
into this repository (`nixos/`).

### Checked on Linux

- `nix build`: the exe builds, no compiler warnings.
- `tests/` (dotnet): 55 tests pass, the last 8 against a real big disc
  built with this module (8.3 GB, its store 7.7 GB):
  - the ISO reader finds the store, which is bigger than 4 GiB and stored
    on the disc in more than one piece (ISO 9660 multi-extent), and reads
    the kernel, initrd and boot loader byte for byte as `xorriso` does;
  - `DiscImage.CopyTo` writes the store as 4 parts (2, 2, 2 and 1.6 GiB),
    each below FAT32's limit and a whole number of 4 KiB blocks, and the
    parts joined are the disc's store byte for byte (with zeros at the
    end);
  - the disc is sona.iso, from sonalinux.com only, with
    its checksum read over HTTPS only;
  - SONAWIN's size: 9 GiB for this disc, more for a bigger one; the plan
    keeps 10 GB on drive C for the download; Sona's own 1 GiB boot
    partition is never taken for a leftover SONAWIN;
  - the answers are read and accepted by `nixos/sona_fromwindows.py`.
- `nixos/test_fromwindows.py`: 53 checks: the answers (refused when
  damaged or odd), the disk plans on made-up partition tables, the
  `configuration.nix` written for the new computer parses as Nix (and still
  does once the first-start lines have taken themselves out), the
  first-start script parses as shell, the `nixos-install` command line,
  the new computer's `flake.lock` locked to the disc's copies, and, with
  stand-ins for `sona-nixos-install` and the disk tools, what is said while
  Sona is installed, and the reason that is shown when that fails.
- In Sona (branch windows-installer-big-disc, with this branch as its
  input): the programs, hardware and installer checks pass; the installed
  system and the disc evaluate; the disc builds.

### A real Windows 11, in a virtual machine

The same Windows 11 Enterprise evaluation as before, in QEMU with OVMF
(Secure Boot off), an NVMe disk of 128 GB, 8 GB of memory. The program ran
unattended (`--answers FILE --yes`), downloading the big disc from a web
server on the host. Each run used a fresh copy of the Windows disk.

- **Windows' side** (every run): the checks passed; the program downloaded
  the 8.3 GB disc and checked its SHA-256, shrank C (by 54 GB next to
  Windows, by 9 GB to replace it), made the 9 GiB SONAWIN, copied the
  kernel, initrd, boot.json and the store as 4 parts (each checked
  against the disc), deleted the download from drive C, put systemd-boot
  on the EFI partition, added the startup entry and set BootNext. About
  two minutes, with the disc on a local web server.
- **The disc, started from SONAWIN**: the firmware started the entry,
  systemd-boot found SONAWIN and started the disc's kernel; the initrd
  joined the 4 parts (`/dev/dm-0`, read-only) and mounted the store from
  it, with SONAWIN mounted read-only at `/iso`. Nothing was copied into
  memory; the machine had 8 GB. The Sona desktop and Linda started, and
  the install window opened; Calamares, the welcome tour and the update
  check did not.
- **Next to Windows** and **replacing Windows**: the disc said what it
  would do (recorded and read back with whisper), counted down, made the
  partitions, installed Sona in about 5 minutes (saying 10, 20 ... 90
  percent) and restarted. At Sona's first start SONAWIN was removed and
  Sona's partition grew over its space while in use (next to Windows to
  49.9 GB; replacing to 119 GB, the whole disk but a 1 GB EFI partition),
  and the lines that do it took themselves out of `configuration.nix`.
  No "Sona installer" startup entry was left. Next to Windows, the boot
  menu listed NixOS (Sona) and Windows Boot Manager; replacing, Windows'
  old entry was gone. Sona reached the desktop and Linda talked (it read
  the welcome tour, recorded and read back).
- **Escape during the countdown**: "Stopped, as you asked"; nothing was
  changed; Escape again stayed in the live desktop. Restarted, Windows
  started, with C, SONAWIN and the recovery partition as before.
- **Undo**: an install made to fail on purpose at its last step, and a
  whole install without the restart followed by `--undo --yes`, both put
  everything back: C exactly 127611699200 bytes again, the 9 GiB SONAWIN
  gone, the EFI folder and the startup entry gone.
- **Failures while installing put the disk back** (seen three times, from
  bugs found on the way, all fixed): the new partitions were removed and
  SONAWIN marked as a boot partition again, so Windows starts as before.
- **The internet**: with the machine's network cut before the disc
  started, the install first failed because Nix 2.35 downloads an input
  locked to GitHub even when its copy is in the store. The new computer's
  `flake.lock` now locks every input to its copy on the disc (and a test
  showed that "Update everything" locks them to GitHub again). What is
  still downloaded while installing: two sources Linda's build fetches with
  `builtins.fetchTree` (espeak-ng and sonic, a few MB). So the disc needs
  the internet, connects first, and stops with nothing changed without it.
  Tested: with the network cut, the final disc said "This computer is not
  on the internet. Plug in a network cable now", waited two minutes, said
  that nothing was changed and restarted into Windows, which started with
  its disk as the program had left it.

Found and fixed on the way: `mount` did not recognise the new ext4
partition (its module was not loaded yet); the welcome tour opened over
the install window and would have taken Escape; the offline options were
put in the wrong place on `nixos-install`'s command line; the first
sentences were lost under the login sound.

### Not tested (December 8)

- No real computer, no real screen reader (Linda was heard only through a
  recording of the virtual machine), no firmware but OVMF.
- Wi-Fi: the test machine had a cable network only, so connecting to the
  Wi-Fi network carried over from Windows was not tried.
- BitLocker, Secure Boot on, a laptop battery, a 4K-sector disk, a second
  disk, Intel RST.
- A restart in the middle of a "replace" install (the way back in).
- The download from sonalinux.com: only parsing and
  a local server. No published disc has the `sona-wininst` folder yet: a
  disc built from Sona with this module has to be published first.


## December 7, 2026: the network installer version (history)

What follows was tested with the network installer, which is gone. The
Windows side is mostly the same; the Sona side was rewritten since.

### 1. Built and checked on Linux

- `nix build`: the exe builds offline with the .NET 8 SDK and Microsoft's
  .NET Framework 4.8 reference assemblies: about 155 KB, no compiler
  warnings. Its manifest asks for administrator rights.
- `nix flake check` / `tests/`: 47 tests of the parts that need no Windows,
  all passing:
  - SHA-512 crypt: both examples of its specification, and the same hash
    as Linux's `mkpasswd` for a password with spaces and a non-ASCII letter.
  - The ISO reader: reads `boot.json`, the kernel, initrd and boot loader
    of a real Sona network installer image byte for byte as `xorriso` does.
  - The answers file: read and accepted by Sona's own installer code
    (`sona_fromwindows.read_answers`, run with Python), and a file changed
    by one byte refused by it.
  - Downloads: a connection broken half way carries on with a Range
    request and ends whole; a file that doesn't match its SHA-256 is
    thrown away; a web page is never taken for a checksum; the newest
    network installer is found in SourceForge's file list.
  - UEFI startup entry bytes (device path, GUID byte order), the disk plan
    (sizes, 1 MiB alignment, the recovery partition never reached, the
    largest size offered fits), and the Windows-to-Linux names (time
    zones, keyboards, languages, user and computer names).

### 2. Sona's side alone, on a made-up Windows disk

A 100 GB disk image laid out as this program leaves it (EFI 100 MB with a
stand-in Windows Boot Manager, MSR, "C:" and Recovery filled with byte
patterns, free space, SONAWIN with the installer and answers), started with
OVMF (UEFI) on an NVMe disk.

- systemd-boot on the EFI partition found SONAWIN as an XBOOTLDR
  partition, started Sona's kernel from it; the initrd found SONAWIN by its
  label and copied the installer into memory.
- The installer read the answers, said what it would do, counted down,
  made the two partitions, installed Sona (5 minutes, with Sona's
  ready-built store), removed SONAWIN and grew Sona's partition from 49 to
  53 GB.
- The installed Sona's boot menu: NixOS (Sona) first, Windows Boot
  Manager second, 5 seconds. Sona started and talked (recorded, read back).
- "C:" and the recovery partition: the same bytes at both ends as before.
- Escape at the last chance: "Stopped, as you asked", nothing changed.
- A failure after the partitions were made (forced): the partition table
  afterwards was the same as before, entry for entry, SONAWIN's type put
  back.

Found and fixed on the way: the step that keeps Wi-Fi networks read a
folder only root can read, and stopped the first install at the very end.

### 3. A real Windows 11, in a virtual machine

Windows 11 Enterprise evaluation (build 26100.1742, Microsoft's own ISO),
installed unattended into QEMU with OVMF (Secure Boot off, no TPM), a 128 GB
NVMe disk laid out as Windows Setup does it (EFI 100 MB, MSR, C:, recovery
at the end), 8 GB of memory, Fast Startup on. The program ran as an
administrator, from a scheduled task, unattended (`--answers FILE --yes`),
downloading Sona's installer image (1.7 GB) from a web server on the host.

- **Next to Windows** (45 GB): the checks found UEFI, GPT, room for up to
  84 GB, no BitLocker, Secure Boot off, Fast Startup on, 8 GB, internet;
  time zone "Central Standard Time" became America/Chicago, keyboard
  00000409 became us. The program downloaded and checked the image, shrank
  C: from 127 to 78 GB, made SONAWIN, copied and checked 1.6 GB onto it,
  put systemd-boot on the EFI partition, added startup entry Boot0003 and
  set BootNext. After the restart the firmware started Boot0003, Sona's
  installer read the answers and installed Sona (its speech recorded and
  read back), removed SONAWIN and its entry and folder, and restarted into
  Sona. Afterwards: C: 72.9 GiB, Sona's boot partition 1 GiB, Sona 44.9 GiB,
  recovery untouched; the boot menu listed NixOS and Windows 11; Sona
  started, Linda talked; host name and time zone were the ones given.
- **Windows from Sona's boot menu**: started Windows once with
  `bootctl set-oneshot auto-windows`, and once by pressing W then Enter in
  the menu. Windows started both times and saw its own partitions as
  before. (W alone only selects Windows; Enter starts it.)
- **Replace Windows**: C: shrank by 4 GB for SONAWIN; after the restart
  the installer erased everything else, installed Sona and grew it to the
  end of the disk: a 1 GB EFI partition and 119 GB of Sona, nothing else.
  Sona started and talked. The temporary startup entries were gone.
  Found in the first run: the installer asked "Look for the internet
  again?" because the wired network had not got its address yet (it went
  on after Enter); it now waits up to 30 seconds for a cable network
  first. And Windows' old startup entry was left pointing at the erased
  EFI partition. A second replace run, with both fixed, asked nothing,
  left no Windows startup entry, and the answers file (with the password
  hash) could no longer be found anywhere in the 10 GB around where SONAWIN
  had been, while other installer files could: it is overwritten before
  the partition is removed. Whether the network wait or luck avoided the
  question the second time can't be told from one run.
- **Putting things back**: an install made to fail on purpose at its last
  step put back the startup entry, the boot loader folder, the partition,
  C:'s size (127611699200 bytes, exactly as before) and Fast Startup. A
  whole install without the restart, followed by `--undo --yes`, did the
  same. Windows started normally afterwards.
- **The window, through UI Automation** (what Narrator and NVDA use): the
  Welcome, What was found, choice and account pages were listed with each
  control's type, name and access key, and gone through by pressing the
  buttons through UI Automation. Every control has a name and an access
  key; the focus starts on the page's text. Found and fixed: the status
  line had a fixed name ("Status"), so a screen reader would have said
  "Status" instead of the news; the size box was a spin box and is now a
  plain text box. Run again after Sona was installed, the program saw that
  its partition was gone and started at Welcome.

### Not tested (then)

- No real computer, no real Windows installation other than the evaluation
  in QEMU, no other firmware than OVMF. Real firmwares differ: some ignore
  BootNext, some only start Windows, some reorder startup entries.
- **No screen reader was run.** The window was only examined through UI
  Automation. NVDA, Narrator and JAWS have not read it. The program's own
  voice (SAPI) was not heard: the test machine had no voice output.
- The download from sonalinux.com: only
  the parsing and a local server were tested. The current published image
  can't be used: it has no `sona-wininst` folder (see below).
- BitLocker (the test machine had no TPM), Secure Boot on (only the check's
  code), a laptop battery, Wi-Fi carried over from Windows, the USB copy of
  the person's folders, an Intel RST / RAID disk, a 4K-sector disk, a
  Windows disk that is not the first disk, a second disk.
- A failure of Sona's installer after Windows was erased (the "way back
  in" entry was made and removed again, but a restart into it was not
  tried).
- The "Restart into Windows" button in Sona's leave window: it is in this
  Sona branch, but the installed test systems came from Sona's main branch.
