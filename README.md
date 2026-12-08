# Sona Linux Installer

A Windows program that installs [Sona](https://github.com/chasecichorz/Sona),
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
- After the restart, Sona's installer talks by itself (Fenrir), says what
  it is going to do, and gives 30 seconds to press Escape and stop before it
  changes anything.

## What it does, step by step

1. **Checks the computer** and says plainly what is in the way:
   - UEFI and a GPT disk. Old legacy-BIOS or MBR computers are refused,
     with an explanation (Sona can still be installed from a USB stick).
   - Free space: next to Windows, Sona needs at least 40 GB (60 or more is
     better), on top of 15 GB Windows keeps free. It asks Windows how far
     drive C can shrink (`Get-PartitionSupportedSize`).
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
   - Memory (4 GB at least) and the internet.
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
4. **Downloads** Sona's network installer image (about 1.7 GB), from
   SourceForge first, then 95alive.net, then paralleledition.xyz. The
   fingerprint (SHA-256) comes from SourceForge over HTTPS (or 95alive.net
   over HTTPS if SourceForge can't be reached; never from the plain-HTTP
   mirror). A download that doesn't match is thrown away and the next place
   is tried. An interrupted download carries on where it stopped. The image
   is kept in `%ProgramData%\SonaLinuxInstaller`, which only administrators
   can change.
5. **A spoken summary** of everything that will happen. Nothing has been
   changed until you press Install and say yes.
6. **The changes**, each written down first in
   `%ProgramData%\SonaLinuxInstaller\state.json`:
   1. BitLocker paused (if on), Fast Startup off.
   2. Drive C shrunk with Windows' own `Resize-Partition`, if needed.
   3. A 4 GB FAT32 partition, label `SONAWIN`, made straight after Sona's
      space (`New-Partition`, `Format-Volume`).
   4. The boot loader (systemd-boot, from Sona's image) copied to
      `\EFI\sona-installer\BOOTX64.EFI` on Windows' EFI partition.
   5. A UEFI startup entry, "Sona installer", added at the end of the boot
      order (Windows stays first).
   6. Sona's installer copied from the image onto SONAWIN (kernel, initrd,
      `nix-store.squashfs`) and each file checked against the image; a
      boot-menu entry for it; and the answers (`sona-answers.json` with its
      SHA-256 in `sona-answers.sha256`).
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
- Sona's image carries a second initrd for this (built by Sona's flake,
  `netinst.nix`): it finds the installer on the partition labelled SONAWIN
  instead of a CD, and copies it all into memory (`copytoram`). So SONAWIN
  is free to be changed, or erased when Windows is replaced.
- `sona.wininst=1` on the kernel's command line tells Sona's installer to
  read the answers (`installer/sona_fromwindows.py` in Sona).

Then Sona's installer:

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
- Afterwards, in both modes: removes SONAWIN, the boot loader copy and the
  temporary startup entry, and grows Sona's partition over SONAWIN's
  space. Wi-Fi networks used while installing are kept for Sona.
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
  Sona is installed, when SONAWIN is removed. The account password is only
  ever written as a hash.

## Requirements

Windows 10 or 11, 64-bit, with .NET Framework 4.8 (part of Windows 10 1903
and later, and of Windows 11). A UEFI computer with a GPT disk, Secure Boot
off, 4 GB of memory or more, the internet, and an administrator account.

## Building

On Linux, with Nix:

    nix build                 # result/SonaLinuxInstaller.exe (about 150 KB)
    nix flake check           # the tests of the parts that need no Windows

or by hand, in `nix develop`:

    dotnet build -c Release -p:EnableWindowsTargeting=true
    cd tests && dotnet run -- PATH/TO/sona-netinst.iso PATH/TO/Sona/installer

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
"...", "iso": "D:\\sona-netinst.iso"` or `"source_url": "http://...",
"sha256": "...", "carry_wifi": false, "cancel_seconds": 30, "allow":
["secureboot"], "restart": true}`.

The log is `%ProgramData%\SonaLinuxInstaller\log.txt`.

## How it was tested

See [TESTING.md](TESTING.md): what was run, with the numbers, and what was
not tested.

## Credits

Parts come from [hop](https://github.com/Arjun-Ingole/hop) by Arjun Ingole
(MIT License): writing UEFI startup entries from Windows, the layout, and
the unattended Windows set-up used for testing. See CREDITS.txt.

GPL-3.0. See LICENSE.
