using System;

namespace FirstSymbol.Lettera
{
    /// <summary>
    /// Raw DEFLATE (RFC 1951) in managed code, for the web player. In a WebGL build with any code optimisation but
    /// Build Times, System.IO.Compression's DeflateStream traps with "unreachable" in its native zlib bridge
    /// (Unity issue UUM-69244, closed as Won't Fix), so a font stored in the asset could not be read there.
    /// <see cref="Inflate"/> reads any deflate stream (a decoder after zlib's puff.c); <see cref="Store"/> writes
    /// uncompressed stored blocks, a valid stream that both this decoder and DeflateStream read.
    /// </summary>
    internal static class ManagedDeflate
    {
        const int MaxBits = 15;
        const int MaxLCodes = 286;
        const int MaxDCodes = 30;
        const int FixLCodes = 288;
        const int MaxStored = 65535;

        static readonly short[] LBase = { 3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258 };
        static readonly short[] LExt = { 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0 };
        static readonly short[] DBase = { 1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577 };
        static readonly short[] DExt = { 0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13 };
        static readonly short[] Order = { 16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15 };

        sealed class Huffman
        {
            public readonly short[] Count = new short[MaxBits + 1];
            public readonly short[] Symbol;
            public Huffman(int symbols) { Symbol = new short[symbols]; }
        }

        sealed class State
        {
            public byte[] Out;
            public int OutCnt;
            public byte[] In;
            public int InCnt;
            public int BitBuf;
            public int BitCnt;
        }

        /// <summary>Inflates <paramref name="input"/> into exactly <paramref name="outputLength"/> bytes; reading stops there, as the stream would.</summary>
        /// <exception cref="InvalidOperationException">The data is not a deflate stream, or ends inside a block.</exception>
        public static byte[] Inflate(byte[] input, int outputLength)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            if (outputLength < 0) throw new ArgumentOutOfRangeException(nameof(outputLength));
            var s = new State { Out = new byte[outputLength], In = input };
            if (outputLength == 0) return s.Out;
            int last;
            do
            {
                last = Bits(s, 1);
                switch (Bits(s, 2))
                {
                    case 0: Stored(s); break;
                    case 1: Fixed(s); break;
                    case 2: Dynamic(s); break;
                    default: throw Bad("invalid block type");
                }
            } while (last == 0 && s.OutCnt < s.Out.Length);
            // A stream that ends short leaves the rest zero, as DeflateStream's reader does.
            return s.Out;
        }

        /// <summary>Wraps <paramref name="data"/> in stored (uncompressed) deflate blocks: 5 bytes more per 64 KB.</summary>
        public static byte[] Store(byte[] data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            int blocks = Math.Max(1, (data.Length + MaxStored - 1) / MaxStored);
            var output = new byte[data.Length + blocks * 5];
            int at = 0;
            for (int b = 0; b < blocks; b++)
            {
                int from = b * MaxStored;
                int len = Math.Min(MaxStored, data.Length - from);
                // BFINAL in bit 0, BTYPE 00, then the block starts on the next byte.
                output[at++] = (byte)(b == blocks - 1 ? 1 : 0);
                output[at++] = (byte)len;
                output[at++] = (byte)(len >> 8);
                output[at++] = (byte)~len;
                output[at++] = (byte)(~len >> 8);
                Buffer.BlockCopy(data, from, output, at, len);
                at += len;
            }
            return output;
        }

        static InvalidOperationException Bad(string what) => new InvalidOperationException("Lettera: the font data is not a valid deflate stream (" + what + ").");

        static int Bits(State s, int need)
        {
            int val = s.BitBuf;
            while (s.BitCnt < need)
            {
                if (s.InCnt >= s.In.Length) throw Bad("data ended early");
                val |= s.In[s.InCnt++] << s.BitCnt;
                s.BitCnt += 8;
            }
            s.BitBuf = val >> need;
            s.BitCnt -= need;
            return val & ((1 << need) - 1);
        }

        static void Stored(State s)
        {
            s.BitBuf = 0;
            s.BitCnt = 0;
            if (s.InCnt + 4 > s.In.Length) throw Bad("data ended early");
            int len = s.In[s.InCnt] | (s.In[s.InCnt + 1] << 8);
            int nlen = s.In[s.InCnt + 2] | (s.In[s.InCnt + 3] << 8);
            s.InCnt += 4;
            if (len != (~nlen & 0xffff)) throw Bad("stored block length does not match its complement");
            if (s.InCnt + len > s.In.Length) throw Bad("data ended early");
            // A stored block may run past the length asked for; the rest is not wanted.
            int take = Math.Min(len, s.Out.Length - s.OutCnt);
            Buffer.BlockCopy(s.In, s.InCnt, s.Out, s.OutCnt, take);
            s.InCnt += len;
            s.OutCnt += take;
        }

        static int Decode(State s, Huffman h)
        {
            int code = 0, first = 0, index = 0;
            for (int len = 1; len <= MaxBits; len++)
            {
                code |= Bits(s, 1);
                int count = h.Count[len];
                if (code - count < first) return h.Symbol[index + (code - first)];
                index += count;
                first += count;
                first <<= 1;
                code <<= 1;
            }
            throw Bad("code out of range");
        }

        static int Construct(Huffman h, short[] length, int offset, int n)
        {
            Array.Clear(h.Count, 0, h.Count.Length);
            for (int symbol = 0; symbol < n; symbol++) h.Count[length[offset + symbol]]++;
            if (h.Count[0] == n) return 0;
            int left = 1;
            for (int len = 1; len <= MaxBits; len++)
            {
                left <<= 1;
                left -= h.Count[len];
                if (left < 0) return left;
            }
            var offs = new short[MaxBits + 1];
            for (int len = 1; len < MaxBits; len++) offs[len + 1] = (short)(offs[len] + h.Count[len]);
            for (int symbol = 0; symbol < n; symbol++)
                if (length[offset + symbol] != 0) h.Symbol[offs[length[offset + symbol]]++] = (short)symbol;
            return left;
        }

        static void Codes(State s, Huffman lencode, Huffman distcode)
        {
            int symbol;
            do
            {
                // The length asked for is reached: what follows is not wanted, as with a stored block.
                if (s.OutCnt == s.Out.Length) return;
                symbol = Decode(s, lencode);
                if (symbol < 256)
                {
                    s.Out[s.OutCnt++] = (byte)symbol;
                }
                else if (symbol > 256)
                {
                    symbol -= 257;
                    if (symbol >= 29) throw Bad("length symbol out of range");
                    int len = LBase[symbol] + Bits(s, LExt[symbol]);
                    int dsym = Decode(s, distcode);
                    if (dsym >= 30) throw Bad("distance symbol out of range");
                    int dist = DBase[dsym] + Bits(s, DExt[dsym]);
                    if (dist > s.OutCnt) throw Bad("distance too far back");
                    byte[] o = s.Out;
                    int from = s.OutCnt - dist;
                    len = Math.Min(len, o.Length - s.OutCnt);
                    for (int i = 0; i < len; i++) o[s.OutCnt++] = o[from + i];
                }
            } while (symbol != 256);
        }

        static Huffman s_FixedLen, s_FixedDist;

        static void Fixed(State s)
        {
            if (s_FixedLen == null)
            {
                var lengths = new short[FixLCodes];
                int symbol = 0;
                for (; symbol < 144; symbol++) lengths[symbol] = 8;
                for (; symbol < 256; symbol++) lengths[symbol] = 9;
                for (; symbol < 280; symbol++) lengths[symbol] = 7;
                for (; symbol < FixLCodes; symbol++) lengths[symbol] = 8;
                var len = new Huffman(FixLCodes);
                Construct(len, lengths, 0, FixLCodes);
                var dl = new short[MaxDCodes];
                for (symbol = 0; symbol < MaxDCodes; symbol++) dl[symbol] = 5;
                var dist = new Huffman(MaxDCodes);
                Construct(dist, dl, 0, MaxDCodes);
                // Two threads may build them at once: each builds whole tables, and the length table is published last.
                s_FixedDist = dist;
                s_FixedLen = len;
            }
            Codes(s, s_FixedLen, s_FixedDist);
        }

        static void Dynamic(State s)
        {
            var lengths = new short[MaxLCodes + MaxDCodes];
            int nlen = Bits(s, 5) + 257;
            int ndist = Bits(s, 5) + 1;
            int ncode = Bits(s, 4) + 4;
            if (nlen > MaxLCodes || ndist > MaxDCodes) throw Bad("too many codes");

            int index;
            for (index = 0; index < ncode; index++) lengths[Order[index]] = (short)Bits(s, 3);
            for (; index < 19; index++) lengths[Order[index]] = 0;
            var lencode = new Huffman(MaxLCodes);
            var distcode = new Huffman(MaxDCodes);
            if (Construct(lencode, lengths, 0, 19) != 0) throw Bad("incomplete code length code");

            index = 0;
            while (index < nlen + ndist)
            {
                int symbol = Decode(s, lencode);
                if (symbol < 16)
                {
                    lengths[index++] = (short)symbol;
                }
                else
                {
                    short len = 0;
                    if (symbol == 16)
                    {
                        if (index == 0) throw Bad("repeat with no first length");
                        len = lengths[index - 1];
                        symbol = 3 + Bits(s, 2);
                    }
                    else if (symbol == 17) symbol = 3 + Bits(s, 3);
                    else symbol = 11 + Bits(s, 7);
                    if (index + symbol > nlen + ndist) throw Bad("too many lengths");
                    while (symbol-- > 0) lengths[index++] = len;
                }
            }

            if (lengths[256] == 0) throw Bad("no end-of-block code");
            int err = Construct(lencode, lengths, 0, nlen);
            if (err < 0 || (err > 0 && nlen - lencode.Count[0] != 1)) throw Bad("incomplete literal/length code");
            err = Construct(distcode, lengths, nlen, ndist);
            if (err < 0 || (err > 0 && ndist - distcode.Count[0] != 1)) throw Bad("incomplete distance code");
            Codes(s, lencode, distcode);
        }
    }
}
