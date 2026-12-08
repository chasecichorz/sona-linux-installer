using System;
using System.Security.Cryptography;
using System.Text;

namespace Sona.Installer
{
    /// <summary>
    /// SHA-512 crypt ("$6$"), the password hash Linux keeps in /etc/shadow,
    /// following Ulrich Drepper's specification (the same as glibc's crypt
    /// and mkpasswd -m sha-512). The password typed in Windows goes to Sona
    /// only in this form: the plain password is never written anywhere.
    /// </summary>
    public static class ShaCrypt
    {
        const string Itoa64 = "./0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
        public const int DefaultRounds = 5000;

        public static string NewSalt()
        {
            var bytes = new byte[12];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            var sb = new StringBuilder();
            foreach (byte b in bytes) sb.Append(Itoa64[b & 63]);
            return sb.ToString(0, 16 > sb.Length ? sb.Length : 16);
        }

        public static string Hash(string password) => Hash(password, NewSalt());

        public static string Hash(string password, string salt, int rounds = DefaultRounds)
        {
            if (salt.Length > 16) salt = salt.Substring(0, 16);
            byte[] p = Encoding.UTF8.GetBytes(password);
            byte[] s = Encoding.UTF8.GetBytes(salt);
            using (var sha = SHA512.Create())
            {
                // Digest B: password, salt, password.
                byte[] b = Digest(sha, p, s, p);
                // Digest A.
                var a = new System.IO.MemoryStream();
                Add(a, p); Add(a, s);
                int len = p.Length;
                for (; len > 64; len -= 64) Add(a, b);
                a.Write(b, 0, len);
                for (int n = p.Length; n > 0; n >>= 1)
                    Add(a, (n & 1) != 0 ? b : p);
                byte[] da = sha.ComputeHash(a.ToArray());

                // DP: the password, once for each of its bytes.
                var dp = new System.IO.MemoryStream();
                for (int i = 0; i < p.Length; i++) Add(dp, p);
                byte[] dpHash = sha.ComputeHash(dp.ToArray());
                byte[] pBytes = Repeat(dpHash, p.Length);

                // DS: the salt, 16 + A[0] times.
                var ds = new System.IO.MemoryStream();
                for (int i = 0; i < 16 + da[0]; i++) Add(ds, s);
                byte[] dsHash = sha.ComputeHash(ds.ToArray());
                byte[] sBytes = Repeat(dsHash, s.Length);

                byte[] c = da;
                for (int r = 0; r < rounds; r++)
                {
                    var m = new System.IO.MemoryStream();
                    if ((r & 1) != 0) Add(m, pBytes); else Add(m, c);
                    if (r % 3 != 0) Add(m, sBytes);
                    if (r % 7 != 0) Add(m, pBytes);
                    if ((r & 1) != 0) Add(m, c); else Add(m, pBytes);
                    c = sha.ComputeHash(m.ToArray());
                }

                var output = new StringBuilder("$6$");
                if (rounds != DefaultRounds) output.Append("rounds=").Append(rounds).Append('$');
                output.Append(salt).Append('$');
                int[][] order =
                {
                    new[] {0, 21, 42}, new[] {22, 43, 1}, new[] {44, 2, 23}, new[] {3, 24, 45},
                    new[] {25, 46, 4}, new[] {47, 5, 26}, new[] {6, 27, 48}, new[] {28, 49, 7},
                    new[] {50, 8, 29}, new[] {9, 30, 51}, new[] {31, 52, 10}, new[] {53, 11, 32},
                    new[] {12, 33, 54}, new[] {34, 55, 13}, new[] {56, 14, 35}, new[] {15, 36, 57},
                    new[] {37, 58, 16}, new[] {59, 17, 38}, new[] {18, 39, 60}, new[] {40, 61, 19},
                    new[] {62, 20, 41},
                };
                foreach (var o in order) B64(output, c[o[0]], c[o[1]], c[o[2]], 4);
                B64(output, 0, 0, c[63], 2);
                return output.ToString();
            }
        }

        static void B64(StringBuilder sb, byte b2, byte b1, byte b0, int n)
        {
            int w = (b2 << 16) | (b1 << 8) | b0;
            for (int i = 0; i < n; i++)
            {
                sb.Append(Itoa64[w & 0x3f]);
                w >>= 6;
            }
        }

        static void Add(System.IO.MemoryStream m, byte[] data) => m.Write(data, 0, data.Length);

        static byte[] Digest(SHA512 sha, params byte[][] parts)
        {
            var m = new System.IO.MemoryStream();
            foreach (var part in parts) Add(m, part);
            return sha.ComputeHash(m.ToArray());
        }

        static byte[] Repeat(byte[] hash, int length)
        {
            var result = new byte[length];
            for (int i = 0; i < length; i++) result[i] = hash[i % hash.Length];
            return result;
        }
    }
}
