# How the Sona Linux Installer was tested

December 7 and 8, 2026, on a Linux computer, in hidden QEMU virtual machines
(no window, no sound out: speech was recorded and read back as text with
whisper). Nothing ran on a real Windows computer, and nothing touched a
real disk. The test tools are kept outside this repository, in the Sona
maintainer's notes (`windows-installer-test`).

## 1. Built and checked on Linux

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

## 2. Sona's side alone, on a made-up Windows disk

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

## 3. A real Windows 11, in a virtual machine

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

## Not tested

- No real computer, no real Windows installation other than the evaluation
  in QEMU, no other firmware than OVMF. Real firmwares differ: some ignore
  BootNext, some only start Windows, some reorder startup entries.
- **No screen reader was run.** The window was only examined through UI
  Automation. NVDA, Narrator and JAWS have not read it. The program's own
  voice (SAPI) was not heard: the test machine had no voice output.
- The download from SourceForge, 95alive.net and paralleledition.xyz: only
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
