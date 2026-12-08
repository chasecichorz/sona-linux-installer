using System;
using System.IO;
using System.Text;

namespace Sona.Installer
{
    /// <summary>
    /// The bytes of a UEFI startup entry (a Boot#### variable, an
    /// EFI_LOAD_OPTION) that starts a file on a GPT partition.
    ///
    /// Adapted from hop by Arjun Ingole (src/Firmware.cs,
    /// https://github.com/Arjun-Ingole/hop), MIT License, Copyright 2026
    /// Arjun Ingole. See CREDITS.txt.
    /// </summary>
    public static class LoadOption
    {
        public const uint Active = 1;

        public static byte[] Build(string description, int partitionNumber, long startLba, long sizeLba,
            Guid partition, string path, byte[] optionalData = null)
        {
            byte[] devicePath = Concat(HardDriveNode(partitionNumber, startLba, sizeLba, partition),
                FilePathNode(path), new byte[] { 0x7F, 0xFF, 0x04, 0x00 });
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(Active);
                writer.Write((ushort)devicePath.Length);
                writer.Write(Encoding.Unicode.GetBytes(description + "\0"));
                writer.Write(devicePath);
                if (optionalData != null) writer.Write(optionalData);
                writer.Flush();
                return stream.ToArray();
            }
        }

        // Media device path, hard drive: a GPT partition named by its GUID.
        static byte[] HardDriveNode(int partitionNumber, long startLba, long sizeLba, Guid partition)
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write((byte)0x04);
                writer.Write((byte)0x01);
                writer.Write((ushort)42);
                writer.Write((uint)partitionNumber);
                writer.Write((ulong)startLba);
                writer.Write((ulong)sizeLba);
                writer.Write(partition.ToByteArray());   // the same byte order as EFI_GUID
                writer.Write((byte)0x02);                // partition format: GPT
                writer.Write((byte)0x02);                // signature type: GUID
                writer.Flush();
                return stream.ToArray();
            }
        }

        // Media device path, file path.
        static byte[] FilePathNode(string path)
        {
            byte[] name = Encoding.Unicode.GetBytes(path + "\0");
            var node = new byte[4 + name.Length];
            node[0] = 0x04;
            node[1] = 0x04;
            BitConverter.GetBytes((ushort)node.Length).CopyTo(node, 2);
            name.CopyTo(node, 4);
            return node;
        }

        public static string Description(byte[] option)
        {
            if (option == null || option.Length < 8) return "";
            int end = 6;
            while (end + 1 < option.Length && (option[end] != 0 || option[end + 1] != 0)) end += 2;
            return Encoding.Unicode.GetString(option, 6, end - 6);
        }

        /// <summary>The partition GUID and file a load option starts, when it names them.</summary>
        public static void Target(byte[] data, out Guid? partition, out string path)
        {
            partition = null;
            path = null;
            if (data == null || data.Length < 8) return;
            string description = Description(data);
            int pathLength = BitConverter.ToUInt16(data, 4);
            int node = 6 + (description.Length + 1) * 2;
            int end = Math.Min(data.Length, node + pathLength);
            while (node + 4 <= end)
            {
                byte type = data[node], subtype = data[node + 1];
                int length = BitConverter.ToUInt16(data, node + 2);
                if (length < 4 || node + length > end || type == 0x7F) break;
                if (type == 0x04 && subtype == 0x01 && length >= 42 && data[node + 41] == 0x02)
                {
                    var g = new byte[16];
                    Array.Copy(data, node + 24, g, 0, 16);
                    partition = new Guid(g);
                }
                else if (type == 0x04 && subtype == 0x04)
                {
                    path = Encoding.Unicode.GetString(data, node + 4, length - 4).TrimEnd('\0');
                }
                node += length;
            }
        }

        static byte[] Concat(params byte[][] parts)
        {
            using (var stream = new MemoryStream())
            {
                foreach (var part in parts) stream.Write(part, 0, part.Length);
                return stream.ToArray();
            }
        }
    }
}
