using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Sona.Installer
{
    /// <summary>
    /// UEFI startup entries (the Boot#### and BootNext variables), written
    /// directly, the way efibootmgr does on Linux.
    ///
    /// Adapted from hop by Arjun Ingole (src/Firmware.cs,
    /// https://github.com/Arjun-Ingole/hop), MIT License, Copyright 2026
    /// Arjun Ingole. See CREDITS.txt.
    /// </summary>
    public static class Firmware
    {
        const string GlobalVariables = "{8BE4DF61-93CA-11D2-AA0D-00E098032B8C}";
        /// <summary>systemd-boot's own variables (LoaderEntryOneShot and the like).</summary>
        const string LoaderVariables = "{4A67B082-0A4C-41CF-B6C7-440B29BB8C4F}";
        const int ErrorEnvVarNotFound = 203;
        const uint FirmwareTypeUefi = 2;
        const uint NonVolatileBootRuntime = 7;

        public static bool IsUefi() => GetFirmwareType(out uint type) && type == FirmwareTypeUefi;

        /// <summary>Throws if startup entries can't be read and written (tried by writing BootOrder back as it is).</summary>
        public static void CheckAccess()
        {
            EnablePrivilege();
            var order = Read("BootOrder", GlobalVariables);
            if (order != null) Write("BootOrder", GlobalVariables, order);
        }

        /// <summary>Adds an entry that starts path on a GPT partition, at the end of BootOrder. Returns its number.</summary>
        public static int CreateBootEntry(string description, int partitionNumber, long startLba, long sizeLba,
            Guid partition, string path)
        {
            EnablePrivilege();
            var order = new List<ushort>(BootOrder());
            int number = FreeNumber(order);
            Write(EntryName(number), GlobalVariables,
                LoadOption.Build(description, partitionNumber, startLba, sizeLba, partition, path));
            // Listed at the end of BootOrder too, so that it shows in the
            // firmware's own boot menu; Windows stays first.
            if (order.Count > 0)
            {
                order.Add((ushort)number);
                WriteBootOrder(order);
            }
            return number;
        }

        public static void SetBootNext(int number)
        {
            EnablePrivilege();
            if (Read(EntryName(number), GlobalVariables) == null)
                throw new InvalidOperationException($"The startup entry Boot{number:X4} no longer exists.");
            Write("BootNext", GlobalVariables, BitConverter.GetBytes((ushort)number));
        }

        public static int? BootNext()
        {
            EnablePrivilege();
            var data = TryRead("BootNext", GlobalVariables);
            return data != null && data.Length >= 2 ? BitConverter.ToUInt16(data, 0) : (int?)null;
        }

        /// <summary>
        /// Tells systemd-boot which entry to start, once. (It would start the
        /// only entry it finds anyway; this makes sure.)
        /// </summary>
        public static void SetLoaderOneShot(string entryId)
        {
            EnablePrivilege();
            Write("LoaderEntryOneShot", LoaderVariables, Encoding.Unicode.GetBytes(entryId + "\0"));
        }

        public static void ClearLoaderOneShot()
        {
            EnablePrivilege();
            Write("LoaderEntryOneShot", LoaderVariables, null);
        }

        public static void DeleteBootEntry(int number)
        {
            EnablePrivilege();
            if (Read(EntryName(number), GlobalVariables) != null) Write(EntryName(number), GlobalVariables, null);
            var order = new List<ushort>(BootOrder());
            if (order.Remove((ushort)number)) WriteBootOrder(order);
            var next = TryRead("BootNext", GlobalVariables);
            if (next != null && next.Length >= 2 && BitConverter.ToUInt16(next, 0) == number)
                Write("BootNext", GlobalVariables, null);
        }

        /// <summary>Numbers of the entries with exactly this description.</summary>
        public static List<int> FindEntries(string description)
        {
            EnablePrivilege();
            var found = new List<int>();
            foreach (int number in EntryNumbers())
            {
                var data = TryRead(EntryName(number), GlobalVariables);
                if (data != null && LoadOption.Description(data) == description) found.Add(number);
            }
            return found;
        }

        static string EntryName(int number) => $"Boot{number:X4}";

        static IEnumerable<int> EntryNumbers()
        {
            var numbers = new SortedSet<int>();
            for (int number = 0; number <= 0xFF; number++) numbers.Add(number);
            try { foreach (ushort number in BootOrder()) numbers.Add(number); } catch (Win32Exception) { }
            return numbers;
        }

        static int FreeNumber(List<ushort> order)
        {
            for (int number = 0; number <= 0xFFFF; number++)
                if (!order.Contains((ushort)number) && Read(EntryName(number), GlobalVariables) == null) return number;
            throw new InvalidOperationException("The firmware has no free startup entries.");
        }

        static ushort[] BootOrder()
        {
            var data = Read("BootOrder", GlobalVariables) ?? new byte[0];
            var order = new ushort[data.Length / 2];
            for (int i = 0; i < order.Length; i++) order[i] = BitConverter.ToUInt16(data, i * 2);
            return order;
        }

        static void WriteBootOrder(List<ushort> order)
        {
            var data = new byte[order.Count * 2];
            for (int i = 0; i < order.Count; i++) BitConverter.GetBytes(order[i]).CopyTo(data, i * 2);
            Write("BootOrder", GlobalVariables, data);
        }

        static byte[] Read(string name, string vendor)
        {
            var buffer = new byte[8192];
            uint length = GetFirmwareEnvironmentVariableEx(name, vendor, buffer, (uint)buffer.Length, out _);
            if (length == 0)
            {
                int error = Marshal.GetLastWin32Error();
                if (error == ErrorEnvVarNotFound) return null;
                throw new Win32Exception(error, $"Could not read the firmware variable {name}.");
            }
            var data = new byte[length];
            Array.Copy(buffer, data, length);
            return data;
        }

        static byte[] TryRead(string name, string vendor)
        {
            try { return Read(name, vendor); }
            catch (Win32Exception) { return null; }
        }

        /// <summary>Writes a variable; null deletes it.</summary>
        static void Write(string name, string vendor, byte[] data)
        {
            bool ok = data == null
                ? SetFirmwareEnvironmentVariableEx(name, vendor, null, 0, NonVolatileBootRuntime)
                : SetFirmwareEnvironmentVariableEx(name, vendor, data, (uint)data.Length, NonVolatileBootRuntime);
            if (!ok)
            {
                int error = Marshal.GetLastWin32Error();
                if (data == null && error == ErrorEnvVarNotFound) return;
                throw new Win32Exception(error, $"Could not write the firmware variable {name}.");
            }
        }

        // Each time, not once: something else in this process can switch the privilege off.
        static void EnablePrivilege()
        {
            const uint TokenAdjustPrivileges = 0x20, TokenQuery = 0x8, PrivilegeEnabled = 0x2;
            if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out var token))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                if (!LookupPrivilegeValue(null, "SeSystemEnvironmentPrivilege", out var luid))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                var privileges = new TokenPrivileges { Count = 1, Luid = luid, Attributes = PrivilegeEnabled };
                if (!AdjustTokenPrivileges(token, false, ref privileges, 0, IntPtr.Zero, IntPtr.Zero) || Marshal.GetLastWin32Error() != 0)
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows did not allow changing startup entries.");
            }
            finally
            {
                CloseHandle(token);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Luid
        {
            public uint Low;
            public int High;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct TokenPrivileges
        {
            public uint Count;
            public Luid Luid;
            public uint Attributes;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFirmwareType(out uint type);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetFirmwareEnvironmentVariableExW")]
        static extern uint GetFirmwareEnvironmentVariableEx(string name, string guid, byte[] buffer, uint size, out uint attributes);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "SetFirmwareEnvironmentVariableExW")]
        static extern bool SetFirmwareEnvironmentVariableEx(string name, string guid, byte[] value, uint size, uint attributes);

        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr handle);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool LookupPrivilegeValue(string system, string name, out Luid luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivileges state, uint length, IntPtr previous, IntPtr returnLength);
    }
}
