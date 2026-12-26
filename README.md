# Sona Linux Installer

A Windows program that installs [Sona](https://github.com/sona-linux/Sona),
the Linux made for blind people, from inside a running Windows 10 or 11,
with no USB stick. Sona can go **next to Windows** (a boot menu offers both
each time the computer starts) or **replace Windows** completely.

It is made for blind people first:

- Only standard Windows controls, each with a name, an access key (Alt and
  the underlined letter) and a Tab order from the top of the page to the
  bottom. It works with NVDA and Narrator (and JAWS).
- Every page begins with a read-only text box that says what the page is
  about. It has the focus when the page opens, so it is read at once and
  can be gone through line by line.
- Every change of status is announced to the screen reader (a UI
  Automation live region), and, when no screen reader is running, spoken by
  the program itself with Windows' own voice (SAPI). The **Speak each
  step** check box (Alt+S) switches its own voice on or off.
- After the restart, Sona's install disc starts as it does from a USB
  stick: the Sona desktop with the Linda screen reader talking. It says
  what it is going to do, and gives 30 seconds to press Escape and stop
  before it changes anything. Then it installs by itself, over the
  internet.

## What it does, step by step

1. **Checks the computer** and says plainly what is in the way:
   - UEFI and a GPT disk. Old legacy-BIOS or MBR computers are refused,
     with an explanation (Sona can still be installed from a USB stick).
   - Free space: next to Windows, Sona needs at least 40 GB (60 or more is
     better), on top of 15 GB Windows keeps free and 6 GB for the download
     while it is on drive C. It asks Windows how far drive C can shrink
     (`Get-PartitionSupportedSize`). The download needs about 7 GB free on
     drive C.
   - BitLocker or Device Encryption (`Win32_EncryptableVolume`). If it is
     on, BitLocker is paused for three restarts while installing. Next to
     Windows, Windows may ask for the recovery key when started from Sona's
     boot menu, so there are buttons to save the recovery key to a file
     and to turn BitLocker off (decrypt).
   - Secure Boot (see below).
   - Fast Startup and hibernation: switched off when installing
     (`powercfg /hibernate off`), because a half-shut-down Windows drive can
     be damaged.
   - On a laptop, the charger must be plugged in.
   - Memory (4 GB at least; 8 GB is better) and the internet.
2. **Choice**: *Next to Windows* (choose the size) or *Replace Windows*.
   Replacing asks twice, naming the exact disk, and offers to copy
   Documents, Desktop, Music, Pictures, Videos and Downloads to a USB drive
   first (with Windows' robocopy).
3. **Your account**: full name, user name, password (twice) and computer
   name, filled in from Windows where it can. The password leaves the
   program only as a SHA-512 crypt hash (`$6$`). If Windows is on Wi-Fi, it
   offers to carry that network and its password over
   (`netsh wlan export profile key=clear`, read and deleted at once).
   Time zone, keyboard layout and language are taken from Windows.
4. **Downloads** Sona's install disc (`sona.iso`, the same file as for a
   USB stick, about 5 GB) from sonalinux.com. The fingerprint (SHA-256,
   the `sona.iso.sha256` file beside the disc) is read from there over
   HTTPS only. A download that doesn't match is thrown away, never
   used. An interrupted download carries on where it
   stopped. The disc is kept in `%ProgramData%\SonaLinuxInstaller`, which
   only administrators can change, and deleted once it is on SONAWIN.
5. **A spoken summary** of everything that will happen. Nothing has been
   changed until you press Install and say yes.
6. **The changes**, each written down first in
   `%ProgramData%\SonaLinuxInstaller\state.json`:
   1. BitLocker paused (if on), Fast Startup off.
   2. Drive C shrunk with Windows' own `Resize-Partition`, if needed.
   3. A 6 GB FAT32 partition, label `SONAWIN`, made straight after Sona's
      space (`New-Partition`, `Format-Volume`). A disc that needs more gets
      more.
   4. The boot loader (systemd-boot, from Sona's image) copied to
      `\EFI\sona-installer\BOOTX64.EFI` on Windows' EFI partition.
   5. A UEFI startup entry, "Sona installer", added at the end of the boot
      order (Windows stays first).
   6. The disc's files copied onto SONAWIN (kernel, initrd, and the store
      `nix-store.squashfs` in parts, see below) and each file checked
      against the disc; a boot-menu entry for it; and the answers
      (`sona-answers.json` with its SHA-256 in `sona-answers.sha256`). The
      downloaded disc is then deleted from drive C.
   7. SONAWIN's drive letter removed and its partition type set to
      XBOOTLDR (`diskpart set id=bc13c2ff-...`).

   If anything fails, everything done so far is put back: startup entry,
   boot loader, partition, the size of drive C, Fast Startup, BitLocker.
7. **Restart now**: sets the one-time `BootNext` to the new entry and
   restarts. Any later restart starts Windows as usual (BootNext is used
   once), so if the installer can't start, the computer simply comes back
   to Windows.

Run the program again afterwards and it offers to restart into the
installer again, or to **remove** everything it made and give the space
back to drive C.

## How the computer starts the installer without a USB stick

```
Before   [EFI][MSR][ C: Windows                         ][Recovery]
After    [EFI][MSR][ C: Windows    ][ space for Sona ][SONAWIN][Recovery]
```

- The firmware starts `\EFI\sona-installer\BOOTX64.EFI` on Windows' EFI
  partition once (BootNext). Many firmwares only start programs from the
  EFI partition, so the boot loader goes there and not on SONAWIN (a lesson
  from hop). It is systemd-boot, about 200 KB.
- systemd-boot reads boot entries from its own partition and from an
  *XBOOTLDR* partition on the same disk. SONAWIN has the XBOOTLDR type, so
  systemd-boot finds `\loader\entries\sona-installer.conf` there and starts
  Sona's kernel and initrd from SONAWIN.
- Sona's install disc carries a second initrd for this. It is made by
  this repository's NixOS module, `nixos/sona-from-windows.nix`, which
  Sona's flake takes as an input and its live disc (`iso.nix`) imports.
  The initrd finds the disc on the partition labelled SONAWIN instead of
  a DVD or USB stick.
- **The store can be bigger than a FAT32 file can be.** The disc's store
  (`nix-store.squashfs`) can pass 4 GiB; FAT32 holds at most 4 GiB less
  one byte in a file, and the firmware can only read FAT. So the program
  writes it as parts of 2 GiB (`nix-store.squashfs.000`, `.001`, ...;
  `boot.json` on the disc says how), the last filled up to 4 KiB with
  zeros. The initrd joins them with the kernel's device mapper (a
  read-only `linear` device over one read-only loop device per part) and
  mounts that as the store. Nothing is copied: the disc's ISO 9660 file
  system stores the file in pieces too, and the program reads them
  (`IsoReader`, multi-extent).
- **Nothing is copied into memory.** The network installer used to copy
  itself into memory (`copytoram`), but the big disc's store would need
  12 GB of memory or more that way. So SONAWIN stays mounted, read-only,
  while Sona is installed, and is removed only at Sona's first start.
- `sona.wininst=1` on the kernel's command line starts the install from
  Windows' answers (`nixos/sona_fromwindows.py`, a system service, which
  talks through Speech Dispatcher next to Linda, and a small window,
  `nixos/sona_fromwindows_window.py`, that takes Escape and Enter). The
  Calamares installer does not open by itself then.

Then the disc:

- **Next to Windows**: makes a 1 GB boot partition (XBOOTLDR, for Sona's
  kernels, because Windows' EFI partition is often only 100 MB) and Sona's
  partition in the space Windows made, and installs Sona with systemd-boot
  on Windows' EFI partition, beside Windows Boot Manager. The boot menu
  beeps (where the computer passes the beep on), shows Sona first and
  Windows second for 5 seconds, and starts Sona. In Sona, the window that
  asks "Shut down, restart, log out or sleep?" has **Restart into Windows**.
- **Replace Windows**: erases every partition on the disk except SONAWIN,
  makes a new EFI partition and Sona's, and keeps a way back in: the
  installer's boot loader and a startup entry on the new EFI partition, so
  a restart before the end starts the installer again instead of nothing.
  SONAWIN is never touched: Sona's partition ends where SONAWIN starts.
- It installs Sona with `sona-nixos-install`, the way the Calamares
  installer on the same disc does: the newest weekly Sona with the newest
  apps, however old the disc is, or the disc's own Sona when the newest
  can't be had. (A disc from before December 25, 2026 has only
  `nixos-install`, and installs its own Sona.) The new computer's
  `flake.nix` and `flake.lock` first point at the copies of Sona and its
  inputs on the disc (every input is locked as a `path:` to its copy,
  keeping GitHub as where it comes from, because Nix 2.35 would download an
  input locked to GitHub again even with its copy in the store). What the
  disc has comes from it, but it does not have all of Sona, so **the
  internet is needed**: the disc connects first (a cable, or the Wi-Fi
  network carried over from Windows) and stops, with nothing changed, if
  the internet can't be reached.
- While it installs, it says how far it is, every ten percent, and once a
  minute that it is still working when there is nothing else to say.
- Afterwards, in both modes: the Wi-Fi network carried over from Windows
  is set up for Sona, the boot loader copy and the temporary startup entry
  go, SONAWIN stops being a boot partition, and the answers are
  overwritten. SONAWIN is still in use, so a few lines in the new
  computer's `configuration.nix` remove it at Sona's first start and grow
  Sona's partition (ext4, while in use) over its space; then those lines
  take themselves out of the file.
- If it fails next to Windows, it removes its new partitions again, so
  Windows starts as before.

## Secure Boot

Sona can't start with Secure Boot on yet: its boot loader and kernel are
not signed. The program finds out (the registry value Windows keeps,
`UEFISecureBootEnabled`) and explains that a sighted helper has to switch
Secure Boot off in the firmware settings, whose screens do not talk. It has
a button that restarts straight into those settings (`shutdown /r /fw`),
and, if BitLocker is on, one to pause BitLocker first (otherwise Windows
asks for its recovery key after Secure Boot is switched off).

What Sona would need to start with Secure Boot on:

- **shim**, the small first-stage boot loader signed by Microsoft's UEFI CA,
  which then trusts a key of the distribution's own (or one the person
  enrolls with MokManager); and
- signed boot files: on NixOS, [Lanzaboote](https://github.com/nix-community/lanzaboote)
  signs Unified Kernel Images with a key of its own. Together with shim
  (and a Sona key enrolled as a MOK, or Sona's key in shim's build, which
  needs Microsoft's review), Sona could start with Secure Boot on. That is
  work in Sona, not in this program; the installer image would need the
  same.

## Safety

- Nothing is changed before the summary and your yes.
- Only the disk Windows is on is touched, and on it only drive C (shrunk,
  with Windows' own tool) and the free space after it. The EFI partition
  gets one folder (`\EFI\sona-installer`), removed again afterwards. The
  recovery partition and other disks are never touched. When Windows is
  replaced, the whole disk Windows is on is erased (after two
  confirmations), other disks are not.
- Every change is written down before it is made, and put back if anything
  fails before the restart, or later with the program's Remove button.
- The download is never used unless its SHA-256 matches.
- The Wi-Fi password, if you allow it, is on SONAWIN in plain text until
  Sona is installed, when the answers are overwritten; it is then in
  Sona's NetworkManager settings, readable only by the administrator. The
  account password is only ever written as a hash.

## Requirements

Windows 10 or 11, 64-bit, with .NET Framework 4.8 (part of Windows 10 1903
and later, and of Windows 11). A UEFI computer with a GPT disk, Secure Boot
off, 4 GB of memory or more (8 is better), about 7 GB free on drive C,
the internet for the download, and an administrator account.

## Building

On Linux, with Nix:

    nix build                 # result/SonaLinuxInstaller.exe (about 150 KB)
    nix flake check           # the tests of the parts that need no Windows,
                              # and of Sona's side (nixos/test_fromwindows.py)

or by hand, in `nix develop`:

    dotnet build -c Release -p:EnableWindowsTargeting=true
    cd tests && dotnet run -- PATH/TO/sona-VERSION-x86_64-linux.iso

C# on .NET Framework 4.8 (WinForms), built with the .NET 8 SDK. The only
package it needs is Microsoft's .NET Framework 4.8 reference assemblies.
On Windows, `dotnet build -c Release` works the same.

Command line, for testing (no window):

    SonaLinuxInstaller.exe --check                    what the checks find
    SonaLinuxInstaller.exe --answers FILE --yes       install with no questions
    SonaLinuxInstaller.exe --undo --yes               remove what was left
    add --serial COM1 to copy the log to a serial port

`FILE` is JSON: `{"mode": "alongside" or "replace", "sona_gb": 45,
"username": "...", "password": "...", "full_name": "...", "hostname":
"...", "iso": "D:\\sona.iso"` or `"source_url": "http://...",
"sha256": "...", "carry_wifi": false, "cancel_seconds": 30, "allow":
["secureboot"], "restart": true}`.

The log is `%ProgramData%\SonaLinuxInstaller\log.txt`.

## Sona's side

`nixos/` is the part that runs on Sona's install disc. Sona's `flake.nix`
has it as an input (`sona-linux-installer`, with
`inputs.nixpkgs.follows = "nixpkgs"`), and `iso.nix` imports
`nixosModules.sona-from-windows` with:

    sona.fromWindows.enable = true;
    sona.fromWindows.hardwareScript = ./installer/sona-hardware.py;

`nix build .#sona-from-windows-files` in Sona builds the boot files alone.
A disc made before this module (before December 2026) has no
`sona-wininst` folder; the program says so and stops.

## How it was tested

See [TESTING.md](TESTING.md): what was run, with the numbers, and what was
not tested.

## Credits

Parts come from [hop](https://github.com/Arjun-Ingole/hop) by Arjun Ingole
(MIT License): writing UEFI startup entries from Windows, the layout, and
the unattended Windows set-up used for testing. See CREDITS.txt.

GPL-3.0. See LICENSE.
