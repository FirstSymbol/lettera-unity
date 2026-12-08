using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using NUnit.Framework;
using UnityEditor;

namespace FirstSymbol.Lettera.Editor.Tests
{
    /// <summary>
    /// The web player reads and writes font payloads with <see cref="ManagedDeflate"/>, since DeflateStream traps in an
    /// optimised WebGL build. It has to agree with DeflateStream both ways, so a font stored by the editor reads on the web.
    /// </summary>
    public class ManagedDeflateTests
    {
        static string FontsFolder()
        {
            string asmdef = AssetDatabase.GUIDToAssetPath(AssetDatabase.FindAssets("FirstSymbol.Lettera.Editor.Tests t:asmdef")[0]);
            return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(asmdef)), "..", "Fonts~");
        }

        static IEnumerable<string> Fonts() => Directory.GetFiles(FontsFolder(), "*.ttf");

        static byte[] Compress(byte[] data, CompressionLevel level)
        {
            using (var output = new MemoryStream())
            {
                using (var deflate = new DeflateStream(output, level, true)) deflate.Write(data, 0, data.Length);
                return output.ToArray();
            }
        }

        static byte[] Decompress(byte[] payload, int length)
        {
            var bytes = new byte[length];
            using (var input = new MemoryStream(payload))
            using (var deflate = new DeflateStream(input, CompressionMode.Decompress))
            {
                int read = 0;
                while (read < length)
                {
                    int n = deflate.Read(bytes, read, length - read);
                    if (n <= 0) break;
                    read += n;
                }
            }
            return bytes;
        }

        static byte[] Random(int length, int seed)
        {
            var bytes = new byte[length];
            new System.Random(seed).NextBytes(bytes);
            return bytes;
        }

        [Test]
        public void Inflate_ReadsWhatDeflateStreamWrote_ForEveryTestFont([Values(CompressionLevel.Optimal, CompressionLevel.Fastest, CompressionLevel.NoCompression)] CompressionLevel level)
        {
            int fonts = 0;
            foreach (string path in Fonts())
            {
                byte[] font = File.ReadAllBytes(path);
                CollectionAssert.AreEqual(font, ManagedDeflate.Inflate(Compress(font, level), font.Length), Path.GetFileName(path));
                fonts++;
            }
            Assert.That(fonts, Is.GreaterThan(0), "no test fonts found");
        }

        [Test]
        public void Inflate_ReadsRepeatsAndNoise()
        {
            var text = new byte[300000];
            for (int i = 0; i < text.Length; i++) text[i] = (byte)"Lettera reads deflate. "[i % 23];
            CollectionAssert.AreEqual(text, ManagedDeflate.Inflate(Compress(text, CompressionLevel.Optimal), text.Length));
            byte[] noise = Random(150000, 7);
            CollectionAssert.AreEqual(noise, ManagedDeflate.Inflate(Compress(noise, CompressionLevel.Optimal), noise.Length));
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(65535)]
        [TestCase(65536)]
        [TestCase(200001)]
        public void Store_IsADeflateStreamBothReadersAgreeOn(int length)
        {
            byte[] data = Random(length, length);
            byte[] stored = ManagedDeflate.Store(data);
            Assert.That(stored.Length, Is.EqualTo(length + 5 * Math.Max(1, (length + 65534) / 65535)));
            CollectionAssert.AreEqual(data, Decompress(stored, length));
            CollectionAssert.AreEqual(data, ManagedDeflate.Inflate(stored, length));
        }

        [Test]
        public void Inflate_StopsAtTheLengthAsked()
        {
            byte[] data = Random(100000, 3);
            byte[] prefix = new byte[1000];
            Array.Copy(data, prefix, prefix.Length);
            CollectionAssert.AreEqual(prefix, ManagedDeflate.Inflate(Compress(data, CompressionLevel.Optimal), prefix.Length));
            CollectionAssert.AreEqual(prefix, ManagedDeflate.Inflate(ManagedDeflate.Store(data), prefix.Length));
        }

        [Test]
        public void Inflate_RefusesDataThatIsNotDeflate()
        {
            // BFINAL 1, BTYPE 11: a block type that does not exist.
            Assert.Throws<InvalidOperationException>(() => ManagedDeflate.Inflate(new byte[] { 0x07, 0, 0, 0 }, 10));
            // A stored block whose length and its complement disagree.
            Assert.Throws<InvalidOperationException>(() => ManagedDeflate.Inflate(new byte[] { 0x01, 4, 0, 4, 0, 1, 2, 3, 4 }, 4));
            // Cut inside a block.
            byte[] payload = Compress(Random(5000, 1), CompressionLevel.Optimal);
            Array.Resize(ref payload, payload.Length / 2);
            Assert.Throws<InvalidOperationException>(() => ManagedDeflate.Inflate(payload, 5000));
        }
    }
}
