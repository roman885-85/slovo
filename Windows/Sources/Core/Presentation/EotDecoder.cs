// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed with this file, You can obtain one at https://mozilla.org/MPL/2.0/.
// Перенесення на C# розпаковувальної частини libeot (Copyright (c) 2013 Brennan T. Vincent); оригінальна ліцензія і файл PATENTS — у Sources/CLibEOT.
// =============================================================================
//  EotDecoder.cs — шрифт EOT (Embedded OpenType) → звичайний TrueType
//  (з Sources/CLibEOT: libeot.c, EOT.c, writeFontFile.c, ctf/*, lzcomp/*,
//  triplet_encodings.c, util/stream.c)
// =============================================================================
//  PowerPoint вшиває шрифти в .pptx як EOT (`ppt/fonts/*.fntdata`), майже
//  завжди стиснуті MicroType Express (MTX). Тут уся дорога назад до .ttf —
//  рядок у рядок за libeot, і результат побайтно той самий, що дає libeot:
//    заголовок EOT версій 1–3 (з тим самим «перебором версій», коли записана
//    версія не сходиться з розміром заголовка) →
//    XOR з 0x50, якщо стоїть прапорець TTEMBED_XORENCRYPTDATA →
//    MTX (TTEMBED_TTCOMPRESSED): три блоки LZCOMP — адаптивний Гаффман,
//    LZ-копії і, можливо, RLE поверх →
//    CTF → таблиці sfnt: glyf і loca з трійок координат і hop-кодів, cvt з
//    дельт, решта — як є; hdmx і VDMX libeot відкидає, тут так само →
//    збирання sfnt: каталог у порядку CTF, вирівнювання на 4 байти,
//    контрольні суми таблиць і checkSumAdjustment у head.
//  Не перенесено (для розпаковування не потрібне): стискання (кодувальник
//  LZCOMP, RUNLENGTHCOMP_PackData, хеш-таблиці), читання й запис файлів,
//  друк помилок, гілку LZCOMP з обмеженим вікном (ptr1_IsSizeLimited:
//  MTX_LZCOMP_Create1 ставить вікно 0x7fffffff, тож libeot туди не заходить).
// =============================================================================

namespace Slovo.Core;

/// Перетворення шрифта EOT (Embedded OpenType) на звичайний TrueType.
///
/// Перенесено з libeot свідомо дослівно: ті самі перевірки, ті самі порядки
/// читання бітів, ті самі «дивні» місця (наприклад, hdmx і VDMX зникають,
/// а таблиці йдуть у порядку CTF, не за абеткою). Тому вихід можна звіряти з
/// libeot побайтно — і він сходиться.
///
/// Усі помилки всередині — це виняток, який `ToTtf` ловить і повертає `null`.
/// Попередження libeot (EOT_WARN_BAD_VERSION — записана версія заголовка не
/// та) шрифту не псують: як і в libeot, розпаковуємо далі.
public static class EotDecoder
{
    /// Байти EOT → байти TTF; `null`, якщо файл зіпсований або це не EOT.
    /// Нічого не кидає назовні.
    public static byte[]? ToTtf(byte[] eot)
    {
        try
        {
            return Decode(eot);
        }
        catch (Exception)
        {
            return null;
        }
    }

    // -------------------------------------------------------------------------
    //  Верхній рівень (libeot.c: EOT2ttf_buffer, writeFontFile.c: writeFontBuffer)
    // -------------------------------------------------------------------------

    /// Прапорці заголовка EOT (flags.h).
    private const uint TtembedTtcompressed = 0x00000004;
    private const uint TtembedXorEncryptData = 0x10000000;
    /// Ключ XOR (writeFontFile.c: ENCRYPTION_KEY).
    private const byte EncryptionKey = 0x50;

    /// Помилка розбору: усе, що libeot повертає як помилку (< EOT_WARN).
    private sealed class EotException(string message) : Exception(message);

    private static EotException Bad(string why) => new(why);

    private static byte[] Decode(byte[] eot)
    {
        var result = ReadHeader(eot, out var header);
        if (result != HeaderResult.Success && result != HeaderResult.WarnBadVersion)
            throw Bad("заголовок EOT: " + result);

        // writeFontBuffer: копія даних шрифта, за потреби — XOR.
        var font = new byte[header.DataSize];
        Array.Copy(eot, (long)header.DataOffset, font, 0, header.DataSize);
        if ((header.Flags & TtembedXorEncryptData) != 0)
        {
            for (int i = 0; i < font.Length; i++)
                font[i] ^= EncryptionKey;
        }
        if ((header.Flags & TtembedTtcompressed) == 0)
            return font;

        var blocks = UnpackMtx(font);
        var tables = ParseCtf(blocks, out bool isTtf);
        return DumpContainer(tables, isTtf);
    }

    // -------------------------------------------------------------------------
    //  Заголовок EOT (EOT.c)
    // -------------------------------------------------------------------------

    /// Коди EOTError, від яких залежить перебір версій заголовка.
    private enum HeaderResult { Success, InsufficientBytes, HeaderTooBig, BogusStringSize, CorruptFile, WarnBadVersion }

    /// Те з EOTMetadata, що потрібне для розпаковування.
    private readonly record struct EotHeader(uint Flags, uint DataOffset, uint DataSize);

    private static uint ReadU32LE(byte[] b, long at) =>
        b[at] | ((uint)b[at + 1] << 8) | ((uint)b[at + 2] << 16) | ((uint)b[at + 3] << 24);

    private static ushort ReadU16LE(byte[] b, long at) => (ushort)(b[at] | (b[at + 1] << 8));

    /// EOTfillMetadata: розбір заголовка. Якщо записана версія не сходиться з
    /// розміром заголовка, libeot пробує сусідні версії — тут так само.
    private static HeaderResult ReadHeader(byte[] bytes, out EotHeader header)
    {
        header = default;
        uint length = (uint)bytes.Length;
        if (length < 8 || length < unchecked(ReadU32LE(bytes, 0) - ReadU32LE(bytes, 4)))
            return HeaderResult.InsufficientBytes;
        if (length < 12)
            return HeaderResult.InsufficientBytes;
        uint totalSize = ReadU32LE(bytes, 0);
        uint fontDataSize = ReadU32LE(bytes, 4);
        int codedVersion = ReadU32LE(bytes, 8) switch
        {
            0x00010000 => 1,
            0x00020001 => 2,
            0x00020002 => 3,
            _ => 0,
        };
        if (codedVersion == 0)
            return HeaderResult.CorruptFile;
        int tryVersion = codedVersion;
        bool bumpedUp = false, knockedDown = false;
        while (true)
        {
            if (fontDataSize > length - 12)
                return HeaderResult.CorruptFile;
            var result = ReadHeaderAs(bytes, 12, length - fontDataSize - 12, tryVersion, totalSize, fontDataSize, out header);
            if (result == HeaderResult.Success)
                return tryVersion == codedVersion ? HeaderResult.Success : HeaderResult.WarnBadVersion;
            if (result == HeaderResult.HeaderTooBig)
            {
                if (knockedDown || tryVersion == 3)
                    return HeaderResult.CorruptFile;
                knockedDown = false;
                bumpedUp = true;
                ++tryVersion;
            }
            else if (result == HeaderResult.InsufficientBytes)
            {
                if (bumpedUp || tryVersion == 1)
                    return HeaderResult.CorruptFile;
                knockedDown = true;
                bumpedUp = false;
                --tryVersion;
            }
            else
            {
                return result;
            }
        }
    }

    /// EOTfillMetadataSpecifyingVersion: заголовок як версія `version`.
    /// `start` — де в `bytes` починається розбір (після перших 12 байтів),
    /// `length` — скільки байтів йому дозволено (без самих даних шрифта).
    private static HeaderResult ReadHeaderAs(byte[] bytes, long start, uint length, int version,
                                             uint totalSize, uint fontDataSize, out EotHeader header)
    {
        header = default;
        long s = 0; // «сканер» libeot — відносно start

        bool Has(long n) => s + n <= length;

        // EOTgetString: розмір (2 байти) і стільки байтів UTF-16.
        HeaderResult SkipString()
        {
            if (s + 2 > length)
                return HeaderResult.InsufficientBytes;
            uint size = ReadU16LE(bytes, start + s);
            s += 2;
            if (size % 2 != 0)
                return HeaderResult.BogusStringSize;
            if (size > length - s)
                return HeaderResult.InsufficientBytes;
            s += size;
            return HeaderResult.Success;
        }

        // EOTgetByteArray: розмір (4 байти) і стільки байтів.
        HeaderResult SkipByteArray()
        {
            if (s + 4 > length)
                return HeaderResult.InsufficientBytes;
            uint size = ReadU32LE(bytes, start + s);
            s += 4;
            if (size > length - s)
                return HeaderResult.InsufficientBytes;
            s += size;
            return HeaderResult.Success;
        }

        if (!Has(4)) return HeaderResult.InsufficientBytes;
        uint flags = ReadU32LE(bytes, start + s);
        s += 4;
        if (!Has(10)) return HeaderResult.InsufficientBytes; // PANOSE
        s += 10;
        if (!Has(1)) return HeaderResult.InsufficientBytes; // Charset
        s += 1;
        if (!Has(1)) return HeaderResult.InsufficientBytes; // Italic
        s += 1;
        if (!Has(4)) return HeaderResult.InsufficientBytes; // Weight
        s += 4;
        if (!Has(2)) return HeaderResult.InsufficientBytes; // fsType
        s += 2;
        if (!Has(2)) return HeaderResult.InsufficientBytes; // MagicNumber
        if (ReadU16LE(bytes, start + s) != 0x504C)
            return HeaderResult.CorruptFile;
        s += 2;
        for (int i = 0; i < 4; i++) // UnicodeRange1–4
        {
            if (!Has(4)) return HeaderResult.InsufficientBytes;
            s += 4;
        }
        for (int i = 0; i < 2; i++) // CodePageRange1–2
        {
            if (!Has(4)) return HeaderResult.InsufficientBytes;
            s += 4;
        }
        if (!Has(4)) return HeaderResult.InsufficientBytes; // CheckSumAdjustment
        s += 22; // + Reserved1–4 і Padding1 — як у libeot, без перевірки
        HeaderResult result;
        if ((result = SkipString()) != HeaderResult.Success) return result; // FamilyName
        s += 2;
        if ((result = SkipString()) != HeaderResult.Success) return result; // StyleName
        s += 2;
        if ((result = SkipString()) != HeaderResult.Success) return result; // VersionName
        s += 2;
        if ((result = SkipString()) != HeaderResult.Success) return result; // FullName
        if (version > 1)
        {
            s += 2;
            if ((result = SkipString()) != HeaderResult.Success) return result; // RootString
            if (version == 3)
            {
                if (!Has(4)) return HeaderResult.InsufficientBytes; // RootStringCheckSum
                s += 4;
                if (!Has(4)) return HeaderResult.InsufficientBytes; // EUDCCodePage + Padding
                s += 6;
                if (!Has(2)) return HeaderResult.InsufficientBytes;
                uint signatureSize = ReadU16LE(bytes, start + s);
                s += 2;
                if (!Has(signatureSize)) return HeaderResult.InsufficientBytes;
                s += signatureSize;
                if (!Has(4)) return HeaderResult.InsufficientBytes; // EUDCFlags
                s += 4;
                if ((result = SkipByteArray()) != HeaderResult.Success) return result; // EUDCFontData
            }
        }
        uint dataOffset = (uint)(s + start);
        // У libeot порівняння unsigned < int, тож int стає unsigned — так само тут.
        uint expectedHeaderSize = unchecked((uint)((int)totalSize - (int)fontDataSize));
        if (dataOffset < expectedHeaderSize)
            return HeaderResult.HeaderTooBig;
        header = new EotHeader(flags, dataOffset, fontDataSize);
        return HeaderResult.Success;
    }

    // -------------------------------------------------------------------------
    //  Потік байтів (util/stream.c)
    // -------------------------------------------------------------------------

    /// Потік байтів — як `struct Stream` у libeot: розмір, «зарезервоване»
    /// місце й позиція. Читання — big-endian. Писати можна лише в межах
    /// зарезервованого (як у libeot: що не влізло — помилка), але сам масив
    /// росте поступово, а не одразу на весь резерв — результат той самий,
    /// а пам'яті менше.
    private sealed class ByteStream
    {
        public byte[] Buf;
        public uint Size;
        public uint Reserved;
        public uint Pos;

        /// constructStream: потік для читання готових байтів.
        public ByteStream(byte[] data)
        {
            Buf = data;
            Size = Reserved = (uint)data.Length;
        }

        private ByteStream(uint reserved)
        {
            Buf = [];
            Reserved = reserved;
        }

        /// constructStream(NULL, 0) + reserve: порожній потік для запису.
        public static ByteStream ForWriting(uint reserved) => new(reserved);

        public byte ReadU8()
        {
            if (Pos >= Size)
                throw Bad("кінець даних");
            return Buf[Pos++];
        }

        public byte PeekU8()
        {
            if (Pos >= Size)
                throw Bad("кінець даних");
            return Buf[Pos];
        }

        public ushort ReadU16()
        {
            if ((long)Pos + 2 > Size)
                throw Bad("кінець даних");
            ushort value = (ushort)((Buf[Pos] << 8) | Buf[Pos + 1]);
            Pos += 2;
            return value;
        }

        public short ReadS16() => unchecked((short)ReadU16());

        public uint ReadU24()
        {
            if ((long)Pos + 3 > Size)
                throw Bad("кінець даних");
            uint value = ((uint)Buf[Pos] << 16) | ((uint)Buf[Pos + 1] << 8) | Buf[Pos + 2];
            Pos += 3;
            return value;
        }

        public uint ReadU32()
        {
            if ((long)Pos + 4 > Size)
                throw Bad("кінець даних");
            uint value = ((uint)Buf[Pos] << 24) | ((uint)Buf[Pos + 1] << 16) | ((uint)Buf[Pos + 2] << 8) | Buf[Pos + 3];
            Pos += 4;
            return value;
        }

        /// seekRelative (лише вперед — інших тут немає).
        public void Skip(uint offset)
        {
            if ((long)Pos + offset > Size)
                throw Bad("перехід за кінець");
            Pos += offset;
        }

        /// seekAbsolute.
        public void Seek(uint pos)
        {
            if (pos > Size)
                throw Bad("перехід за кінець");
            Pos = pos;
        }

        /// seekRelativeThroughReserve (лише вперед).
        public void SkipThroughReserve(uint offset)
        {
            if (offset > Reserved - Pos)
                throw Bad("перехід за резерв");
            Pos += offset;
        }

        /// seekAbsoluteThroughReserve.
        public void SeekThroughReserve(uint pos)
        {
            if (pos > Reserved)
                throw Bad("перехід за резерв");
            Pos = pos;
        }

        /// CHK_RES: чи є ще `n` байтів резерву; масив за потреби росте.
        private void Room(uint n)
        {
            if (n > Reserved - Pos)
                throw Bad("бракує зарезервованого місця");
            Grow((long)Pos + n);
        }

        private void Grow(long needed)
        {
            if (needed <= Buf.Length)
                return;
            long size = Math.Max(needed, Math.Max(256L, (long)Buf.Length * 2));
            size = Math.Min(size, Math.Min((long)Reserved, Array.MaxLength));
            if (size < needed)
                throw Bad("завеликий потік");
            Array.Resize(ref Buf, (int)size);
        }

        /// FIX_SIZE: розмір — найдальше записане місце.
        private void Advance(uint n)
        {
            Pos += n;
            if (Pos > Size)
                Size = Pos;
        }

        public void WriteU8(byte value)
        {
            Room(1);
            Buf[Pos] = value;
            Advance(1);
        }

        public void WriteU16(ushort value)
        {
            Room(2);
            Buf[Pos] = (byte)(value >> 8);
            Buf[Pos + 1] = (byte)value;
            Advance(2);
        }

        public void WriteS16(short value) => WriteU16(unchecked((ushort)value));

        public void WriteU32(uint value)
        {
            Room(4);
            Buf[Pos] = (byte)(value >> 24);
            Buf[Pos + 1] = (byte)(value >> 16);
            Buf[Pos + 2] = (byte)(value >> 8);
            Buf[Pos + 3] = (byte)value;
            Advance(4);
        }

        /// streamCopy: `length` байтів з `from` у `to`.
        public static void Copy(ByteStream from, ByteStream to, uint length)
        {
            if (length > from.Size || from.Pos > from.Size - length)
                throw Bad("кінець даних");
            if (length > to.Reserved || to.Pos > to.Reserved - length)
                throw Bad("бракує зарезервованого місця");
            to.Grow((long)to.Pos + length);
            Array.Copy(from.Buf, (long)from.Pos, to.Buf, (long)to.Pos, length);
            to.Advance(length);
            from.Pos += length;
        }

        /// Готові байти: перші Size байтів масиву.
        public byte[] ToArray() => Buf.Length == Size ? Buf : Buf.AsSpan(0, (int)Size).ToArray();
    }

    /// BEReadRestAsU32: чотири байти з `at` як big-endian; якщо до `end`
    /// лишилося менше — що є, доповнене нулями справа.
    private static uint ChunkU32(byte[] buf, uint at, uint end)
    {
        uint rest = end - at;
        uint value = (uint)buf[at] << 24;
        if (rest >= 2) value |= (uint)buf[at + 1] << 16;
        if (rest >= 3) value |= (uint)buf[at + 2] << 8;
        if (rest >= 4) value |= buf[at + 3];
        return value;
    }

    // -------------------------------------------------------------------------
    //  MTX: три блоки LZCOMP (lzcomp/liblzcomp.c: unpackMtx)
    // -------------------------------------------------------------------------

    /// unpackMtx: заголовок MTX (версія, copyLimit, зсуви блоків 2 і 3 —
    /// по 3 байти) і три блоки, кожен розпакований окремо.
    private static ByteStream[] UnpackMtx(byte[] font)
    {
        var s = new ByteStream(font);
        byte version = s.ReadU8();
        s.ReadU24(); // copyLimit — для розпаковування не потрібен
        uint offset0 = 10, offset1 = s.ReadU24(), offset2 = s.ReadU24();
        if (offset1 < offset0 || offset2 < offset1 || offset2 > s.Size)
            throw Bad("MTX: зсуви блоків");
        uint[] offsets = [offset0, offset1, offset2];
        uint[] sizes = [offset1 - offset0, offset2 - offset1, s.Size - offset2];
        var blocks = new ByteStream[3];
        for (int i = 0; i < 3; i++)
            blocks[i] = new ByteStream(Lzcomp.Unpack(font, offsets[i], sizes[i], version));
        return blocks;
    }

    /// Читання бітів з пам'яті — старший біт байта першим (lzcomp/bitio.c).
    private sealed class BitReader(byte[] data, long start, long size)
    {
        private long index;
        private int bitCount;  // input_bit_count
        private int bitBuffer; // input_bit_buffer (unsigned short)

        /// MTX_BITIO_input_bit.
        public bool InputBit()
        {
            if (bitCount == 0)
            {
                if (index >= size)
                    throw Bad("LZCOMP: кінець даних");
                bitBuffer = data[start + index++];
                bitCount = 7;
            }
            else
            {
                bitCount--;
            }
            bitBuffer = (bitBuffer << 1) & 0xFFFF;
            return (bitBuffer & 0x100) != 0;
        }

        /// MTX_BITIO_ReadValue: `bits` бітів, старший першим.
        public uint ReadValue(int bits)
        {
            uint value = 0;
            for (int i = bits - 1; i >= 0; i--)
            {
                value <<= 1;
                if (InputBit())
                    value |= 1;
            }
            return value;
        }
    }

    /// Адаптивний код Гаффмана (lzcomp/ahuff.c) — лише читання.
    /// Дерево в масиві: корінь — 1, листки — від `range`; ваги впорядковані
    /// за спаданням індексу, і після кожного символу дерево оновлюється
    /// (UpdateWeight з перестановками вузлів рівної ваги).
    private sealed class AdaptiveHuffman
    {
        private struct Node
        {
            public short Up;
            public short Left;
            public short Right;
            public short Code; // < 0 — внутрішній вузол
            public long Weight;
        }

        private const short Root = 1;
        private readonly Node[] tree;
        private readonly short[] symbolIndex;
        private readonly BitReader bits;

        /// MTX_AHUFF_Create: символи [0 .. range-1].
        public AdaptiveHuffman(BitReader bits, int range)
        {
            this.bits = bits;
            symbolIndex = new short[range];
            tree = new Node[2 * range];
            int limit = 2 * range;
            for (int i = 2; i < limit; i++)
            {
                tree[i].Up = (short)(i / 2);
                tree[i].Weight = 1;
            }
            for (int i = 1; i < range; i++)
            {
                tree[i].Left = (short)(2 * i);
                tree[i].Right = (short)(2 * i + 1);
            }
            for (int i = 0; i < range; i++)
            {
                tree[i].Code = -1;
                tree[range + i].Code = (short)i;
                tree[range + i].Left = -1;
                tree[range + i].Right = -1;
                symbolIndex[i] = (short)(range + i);
            }
            InitWeight(Root);
            // У libeot умова — bitCount2 != 0, а він ненульовий саме для 256 < range < 512.
            if (range > 256 && range < 512)
            {
                UpdateWeight(symbolIndex[256]);
                UpdateWeight(symbolIndex[257]);
                for (int i = 0; i < 12; i++) // DUP2
                    UpdateWeight(symbolIndex[range - 3]);
                for (int i = 0; i < 6; i++) // DUP4
                    UpdateWeight(symbolIndex[range - 2]);
            }
            else
            {
                for (int j = 0; j < 2; j++)
                {
                    for (int i = 0; i < range; i++)
                        UpdateWeight(symbolIndex[i]);
                }
            }
        }

        /// init_weight: вага внутрішнього вузла — сума ваг дітей.
        private long InitWeight(int a)
        {
            if (tree[a].Code < 0)
                tree[a].Weight = InitWeight(tree[a].Left) + InitWeight(tree[a].Right);
            return tree[a].Weight;
        }

        /// SwapNodes: міняє місцями вузли a і b (батьки лишаються на місцях).
        private void SwapNodes(short a, short b)
        {
            var t = tree;
            short upa = t[a].Up;
            short upb = t[b].Up;
            (t[a], t[b]) = (t[b], t[a]);
            t[a].Up = upa;
            t[b].Up = upb;
            short code = t[a].Code;
            if (code < 0)
            {
                t[t[a].Left].Up = a;
                t[t[a].Right].Up = a;
            }
            else
            {
                symbolIndex[code] = a;
            }
            code = t[b].Code;
            if (code < 0)
            {
                t[t[b].Left].Up = b;
                t[t[b].Right].Up = b;
            }
            else
            {
                symbolIndex[code] = b;
            }
        }

        /// UpdateWeight: +1 до ваги вузла a і всіх його предків.
        private void UpdateWeight(short a)
        {
            var t = tree;
            for (; a != Root; a = t[a].Up)
            {
                long weightA = t[a].Weight;
                short b = (short)(a - 1);
                if (t[b].Weight == weightA)
                {
                    do
                    {
                        b--;
                    } while (t[b].Weight == weightA);
                    b++;
                    if (b > Root)
                    {
                        SwapNodes(a, b);
                        a = b;
                    }
                }
                t[a].Weight = ++weightA;
            }
            t[a].Weight++;
        }

        /// MTX_AHUFF_ReadSymbol: від кореня бітами до листка.
        public int ReadSymbol()
        {
            short a = Root;
            short symbol;
            do
            {
                a = bits.InputBit() ? tree[a].Right : tree[a].Left;
                symbol = tree[a].Code;
            } while (symbol < 0);
            UpdateWeight(a);
            return symbol;
        }
    }

    /// Розпакування одного блока LZCOMP (lzcomp/lzcomp.c, гілка DECOMPRESS_ON).
    private static class Lzcomp
    {
        /// Найбільша відстань, за якою копія ще коротка (max_2Byte_Dist).
        private const long Max2ByteDist = 512;
        /// Найбільший розпакований блок (max_DecodedBlockSize).
        private const long MaxDecodedBlockSize = 256L * 1024 * 1024;
        /// Наперед заповнений початок вікна (preLoadSize).
        private const long PreLoadSize = 2 * 32 * 96 + 4 * 256;
        private const int LenWidth = 3;
        private const int DistWidth = 3;
        private const long DistMin = 1;
        private const long LenMin = 2;

        /// MTX_LZCOMP_UnPackMemory + Decode.
        public static byte[] Unpack(byte[] data, long start, long size, byte version)
        {
            var bits = new BitReader(data, start, size);
            bool usingRunLength = version != 1 && bits.InputBit();
            var distCoder = new AdaptiveHuffman(bits, 1 << DistWidth);
            var lenCoder = new AdaptiveHuffman(bits, 1 << LenWidth);
            long outLen = bits.ReadValue(24);

            // SetDistRange: скільки трійок бітів треба на відстань і які номери в DUP2/4/6.
            long numDistRanges = 1;
            long distMax = DistMin + (1L << (DistWidth * (int)numDistRanges)) - 1;
            while (distMax < outLen)
            {
                numDistRanges++;
                distMax = DistMin + (1L << (DistWidth * (int)numDistRanges)) - 1;
            }
            long dup2 = 256 + (1L << LenWidth) * numDistRanges;
            long dup4 = dup2 + 1;
            long dup6 = dup4 + 1;
            long numSyms = dup6 + 1;

            // Вікно: наперед заповнений початок і весь вихід (вікно 0x7fffffff, тож не обмежене).
            var ptr1 = new byte[outLen + PreLoadSize];
            var symCoder = new AdaptiveHuffman(bits, (int)numSyms);

            // InitializeModel(t, false).
            long i = 0;
            for (int k = 0; k < 32; k++)
            {
                for (int j = 0; j < 96; j++)
                {
                    ptr1[i++] = (byte)k;
                    ptr1[i++] = (byte)j;
                }
            }
            for (int j = 0; i < PreLoadSize && j < 256; j++)
            {
                ptr1[i++] = (byte)j;
                ptr1[i++] = (byte)j;
                ptr1[i++] = (byte)j;
                ptr1[i++] = (byte)j;
            }

            var plain = usingRunLength ? null : new byte[outLen];
            var runLength = usingRunLength ? new RunLengthOutput(outLen) : null;
            long index = 0;
            const long p = PreLoadSize; // ptr1 у libeot зсунуто на preLoadSize

            void Emit(byte value)
            {
                if (runLength != null)
                    runLength.Save(value);
                else
                    plain![index++] = value;
            }

            for (long pos = 0; pos < outLen;)
            {
                int symbol = symCoder.ReadSymbol();
                byte value;
                if (symbol < 256)
                {
                    value = (byte)symbol; // буквальний байт
                }
                else if (symbol == dup2)
                {
                    value = ptr1[p + pos - 2]; // однобайтова копія
                }
                else if (symbol == dup4)
                {
                    value = ptr1[p + pos - 4];
                }
                else if (symbol == dup6)
                {
                    value = ptr1[p + pos - 6];
                }
                else
                {
                    // Копія: довжина, потім відстань.
                    long length = DecodeLength(lenCoder, symbol, outLen, out long distRanges);
                    long distance = DecodeDistance(distCoder, distRanges);
                    if (distance >= Max2ByteDist)
                        length++;
                    long start2 = pos - distance - length + 1;
                    if (length > outLen - pos)
                        throw Bad("LZCOMP: копія за кінець");
                    if (distance + length - 1 > pos + PreLoadSize)
                        throw Bad("LZCOMP: копія до початку");
                    for (long j = 0; j < length; j++)
                    {
                        value = ptr1[p + start2 + j];
                        ptr1[p + pos++] = value;
                        Emit(value);
                    }
                    continue;
                }
                ptr1[p + pos++] = value;
                Emit(value);
            }
            return runLength != null ? runLength.ToArray() : plain!;
        }

        /// DecodeLength: довжина копії; заодно — скільки трійок бітів у відстані.
        private static long DecodeLength(AdaptiveHuffman lenCoder, int symbol, long outLen, out long numDistRanges)
        {
            const long mask = 1L << (LenWidth - 1);
            long value = 0;
            bool firstTime = true;
            bool done;
            numDistRanges = 0;
            do
            {
                long bits;
                if (firstTime)
                {
                    bits = symbol - 256;
                    firstTime = false;
                    numDistRanges = bits / (1L << LenWidth) + 1;
                    bits %= 1L << LenWidth;
                }
                else
                {
                    bits = lenCoder.ReadSymbol();
                }
                done = (bits & mask) == 0;
                bits &= ~mask;
                value <<= LenWidth - 1;
                value |= bits;
                if (value > outLen)
                    throw Bad("LZCOMP: завелика довжина");
            } while (!done);
            return value + LenMin;
        }

        /// DecodeDistance2: відстань — `distRanges` символів по 3 біти.
        private static long DecodeDistance(AdaptiveHuffman distCoder, long distRanges)
        {
            long value = 0;
            for (long i = distRanges; i > 0; i--)
            {
                long bits = distCoder.ReadSymbol();
                value <<= DistWidth;
                value |= bits;
            }
            return value + DistMin;
        }

        /// Розгортання RLE на виході (MTX_RUNLENGTHCOMP_SaveBytes):
        /// перший байт — «втеча»; втеча+0 — сама втеча; втеча+n+байт — байт n разів.
        private sealed class RunLengthOutput(long initialSize)
        {
            private const byte InitialState = 100, NormalState = 0, SeenEscapeState = 1, NeedByteState = 2;
            private byte state = InitialState;
            private byte escape;
            private byte count;
            private byte[] buf = new byte[initialSize];
            private long index;

            public void Save(byte value)
            {
                if (state == NormalState)
                {
                    if (value == escape)
                        state = SeenEscapeState;
                    else
                        Put(value, 1);
                }
                else if (state == SeenEscapeState)
                {
                    if ((count = value) == 0)
                    {
                        Put(escape, 1);
                        state = NormalState;
                    }
                    else
                    {
                        state = NeedByteState;
                    }
                }
                else if (state == NeedByteState)
                {
                    Put(value, count);
                    state = NormalState;
                }
                else
                {
                    escape = value;
                    state = NormalState;
                }
            }

            /// `n` разів байт `value`; понад MaxDecodedBlockSize — помилка (GrowOutput).
            private void Put(byte value, long n)
            {
                long needed = index + n;
                if (needed > buf.Length)
                {
                    if (needed > MaxDecodedBlockSize)
                        throw Bad("LZCOMP: завеликий блок");
                    long size = Math.Min(needed + (buf.Length >> 1), MaxDecodedBlockSize);
                    Array.Resize(ref buf, (int)size);
                }
                for (long i = 0; i < n; i++)
                    buf[index++] = value;
            }

            public byte[] ToArray() => buf.AsSpan(0, (int)index).ToArray();
        }
    }

    // -------------------------------------------------------------------------
    //  CTF → таблиці sfnt (ctf/parseCTF.c, ctf/parseTTF.c)
    // -------------------------------------------------------------------------

    /// Таблиця sfnt (struct SFNTTable): тег, дані (перші BufSize байтів Buf),
    /// зсув і контрольна сума.
    private sealed class SfntTable(byte[] tag)
    {
        public readonly byte[] Tag = tag;
        public byte[]? Buf;
        public uint BufSize;
        public uint Offset;
        public uint Checksum;

        public bool Is(string name) =>
            Tag[0] == name[0] && Tag[1] == name[1] && Tag[2] == name[2] && Tag[3] == name[3];
    }

    /// Трійка кодування координат (triplet_encodings.c,
    /// http://www.w3.org/Submission/MTX/#TripletEncoding).
    private readonly record struct Triplet(int ByteCount, int XBits, int YBits, int DeltaX, int DeltaY, int XSign, int YSign);

    private static readonly Triplet[] TripletEncodings =
    [
        new(2, 0, 8, 0, 0, 0, -1), new(2, 0, 8, 0, 0, 0, 1), new(2, 0, 8, 0, 256, 0, -1), new(2, 0, 8, 0, 256, 0, 1),
        new(2, 0, 8, 0, 512, 0, -1), new(2, 0, 8, 0, 512, 0, 1), new(2, 0, 8, 0, 768, 0, -1), new(2, 0, 8, 0, 768, 0, 1),
        new(2, 0, 8, 0, 1024, 0, -1), new(2, 0, 8, 0, 1024, 0, 1), new(2, 8, 0, 0, 0, -1, 0), new(2, 8, 0, 0, 0, 1, 0),
        new(2, 8, 0, 256, 0, -1, 0), new(2, 8, 0, 256, 0, 1, 0), new(2, 8, 0, 512, 0, -1, 0), new(2, 8, 0, 512, 0, 1, 0),
        new(2, 8, 0, 768, 0, -1, 0), new(2, 8, 0, 768, 0, 1, 0), new(2, 8, 0, 1024, 0, -1, 0), new(2, 8, 0, 1024, 0, 1, 0),
        new(2, 4, 4, 1, 1, -1, -1), new(2, 4, 4, 1, 1, 1, -1), new(2, 4, 4, 1, 1, -1, 1), new(2, 4, 4, 1, 1, 1, 1),
        new(2, 4, 4, 1, 17, -1, -1), new(2, 4, 4, 1, 17, 1, -1), new(2, 4, 4, 1, 17, -1, 1), new(2, 4, 4, 1, 17, 1, 1),
        new(2, 4, 4, 1, 33, -1, -1), new(2, 4, 4, 1, 33, 1, -1), new(2, 4, 4, 1, 33, -1, 1), new(2, 4, 4, 1, 33, 1, 1),
        new(2, 4, 4, 1, 49, -1, -1), new(2, 4, 4, 1, 49, 1, -1), new(2, 4, 4, 1, 49, -1, 1), new(2, 4, 4, 1, 49, 1, 1),
        new(2, 4, 4, 17, 1, -1, -1), new(2, 4, 4, 17, 1, 1, -1), new(2, 4, 4, 17, 1, -1, 1), new(2, 4, 4, 17, 1, 1, 1),
        new(2, 4, 4, 17, 17, -1, -1), new(2, 4, 4, 17, 17, 1, -1), new(2, 4, 4, 17, 17, -1, 1), new(2, 4, 4, 17, 17, 1, 1),
        new(2, 4, 4, 17, 33, -1, -1), new(2, 4, 4, 17, 33, 1, -1), new(2, 4, 4, 17, 33, -1, 1), new(2, 4, 4, 17, 33, 1, 1),
        new(2, 4, 4, 17, 49, -1, -1), new(2, 4, 4, 17, 49, 1, -1), new(2, 4, 4, 17, 49, -1, 1), new(2, 4, 4, 17, 49, 1, 1),
        new(2, 4, 4, 33, 1, -1, -1), new(2, 4, 4, 33, 1, 1, -1), new(2, 4, 4, 33, 1, -1, 1), new(2, 4, 4, 33, 1, 1, 1),
        new(2, 4, 4, 33, 17, -1, -1), new(2, 4, 4, 33, 17, 1, -1), new(2, 4, 4, 33, 17, -1, 1), new(2, 4, 4, 33, 17, 1, 1),
        new(2, 4, 4, 33, 33, -1, -1), new(2, 4, 4, 33, 33, 1, -1), new(2, 4, 4, 33, 33, -1, 1), new(2, 4, 4, 33, 33, 1, 1),
        new(2, 4, 4, 33, 49, -1, -1), new(2, 4, 4, 33, 49, 1, -1), new(2, 4, 4, 33, 49, -1, 1), new(2, 4, 4, 33, 49, 1, 1),
        new(2, 4, 4, 49, 1, -1, -1), new(2, 4, 4, 49, 1, 1, -1), new(2, 4, 4, 49, 1, -1, 1), new(2, 4, 4, 49, 1, 1, 1),
        new(2, 4, 4, 49, 17, -1, -1), new(2, 4, 4, 49, 17, 1, -1), new(2, 4, 4, 49, 17, -1, 1), new(2, 4, 4, 49, 17, 1, 1),
        new(2, 4, 4, 49, 33, -1, -1), new(2, 4, 4, 49, 33, 1, -1), new(2, 4, 4, 49, 33, -1, 1), new(2, 4, 4, 49, 33, 1, 1),
        new(2, 4, 4, 49, 49, -1, -1), new(2, 4, 4, 49, 49, 1, -1), new(2, 4, 4, 49, 49, -1, 1), new(2, 4, 4, 49, 49, 1, 1),
        new(3, 8, 8, 1, 1, -1, -1), new(3, 8, 8, 1, 1, 1, -1), new(3, 8, 8, 1, 1, -1, 1), new(3, 8, 8, 1, 1, 1, 1),
        new(3, 8, 8, 1, 257, -1, -1), new(3, 8, 8, 1, 257, 1, -1), new(3, 8, 8, 1, 257, -1, 1), new(3, 8, 8, 1, 257, 1, 1),
        new(3, 8, 8, 1, 513, -1, -1), new(3, 8, 8, 1, 513, 1, -1), new(3, 8, 8, 1, 513, -1, 1), new(3, 8, 8, 1, 513, 1, 1),
        new(3, 8, 8, 257, 1, -1, -1), new(3, 8, 8, 257, 1, 1, -1), new(3, 8, 8, 257, 1, -1, 1), new(3, 8, 8, 257, 1, 1, 1),
        new(3, 8, 8, 257, 257, -1, -1), new(3, 8, 8, 257, 257, 1, -1), new(3, 8, 8, 257, 257, -1, 1), new(3, 8, 8, 257, 257, 1, 1),
        new(3, 8, 8, 257, 513, -1, -1), new(3, 8, 8, 257, 513, 1, -1), new(3, 8, 8, 257, 513, -1, 1), new(3, 8, 8, 257, 513, 1, 1),
        new(3, 8, 8, 513, 1, -1, -1), new(3, 8, 8, 513, 1, 1, -1), new(3, 8, 8, 513, 1, -1, 1), new(3, 8, 8, 513, 1, 1, 1),
        new(3, 8, 8, 513, 257, -1, -1), new(3, 8, 8, 513, 257, 1, -1), new(3, 8, 8, 513, 257, -1, 1), new(3, 8, 8, 513, 257, 1, 1),
        new(3, 8, 8, 513, 513, -1, -1), new(3, 8, 8, 513, 513, 1, -1), new(3, 8, 8, 513, 513, -1, 1), new(3, 8, 8, 513, 513, 1, 1),
        new(4, 12, 12, 0, 0, -1, -1), new(4, 12, 12, 0, 0, 1, -1), new(4, 12, 12, 0, 0, -1, 1), new(4, 12, 12, 0, 0, 1, 1),
        new(5, 16, 16, 0, 0, -1, -1), new(5, 16, 16, 0, 0, 1, -1), new(5, 16, 16, 0, 0, -1, 1), new(5, 16, 16, 0, 0, 1, 1),
    ];

    /// Те з maxp, що потрібне для оцінки розміру glyf (struct TTFmaxpData).
    private readonly record struct MaxpData(ushort NumGlyphs, ushort MaxPoints, ushort MaxContours, ushort MaxSizeOfInstructions);

    /// parseCTF: каталог таблиць з першого блока, таблиці — у тому ж порядку;
    /// glyf і loca відновлюються з усіх трьох блоків, cvt — з дельт.
    private static List<SfntTable> ParseCtf(ByteStream[] streams, out bool isTtf)
    {
        isTtf = false;
        var s0 = streams[0];
        // parseOffsetTable
        s0.ReadU32(); // scalarType
        uint numTables = s0.ReadU16();
        s0.ReadU16(); // searchRange
        s0.ReadU16(); // entrySelector
        s0.ReadU16(); // rangeShift
        // запис каталогу — 16 байтів: тег, контрольна сума, зсув, довжина
        if (numTables > (s0.Size - s0.Pos) / 16)
            throw Bad("CTF: завеликий каталог");
        var tables = new List<SfntTable>((int)numTables + 1);
        uint totalTableSize = 0;
        for (uint i = 0; i < numTables; i++)
        {
            var tag = new byte[4];
            for (int j = 0; j < 4; j++)
                tag[j] = s0.ReadU8();
            var entry = new SfntTable(tag);
            // hdmx і VDMX libeot поки не відновлює і просто викидає.
            if (entry.Is("hdmx") || entry.Is("VDMX"))
            {
                s0.Skip(12);
                continue;
            }
            tables.Add(entry);
            s0.Skip(4); // контрольна сума — не потрібна, порахуємо свою
            entry.Offset = s0.ReadU32();
            entry.BufSize = s0.ReadU32();
            // таблиці лежать у блоці 0 без перекриття, тож разом не довші за нього
            if (entry.BufSize > s0.Size - totalTableSize)
                throw Bad("CTF: таблиця за межами");
            totalTableSize += entry.BufSize;
        }

        SfntTable? glyf = null, loca = null, maxp = null, head = null, hmtx = null;
        foreach (var table in tables)
        {
            bool loadTable = true;
            if (table.Is("loca"))
            {
                loca = table;
                loadTable = false;
            }
            else if (table.Is("glyf"))
            {
                glyf = table;
                loadTable = false;
            }
            else if (table.Is("maxp"))
            {
                maxp = table;
            }
            else if (table.Is("head"))
            {
                head = table;
            }
            else if (table.Is("hmtx"))
            {
                hmtx = table;
            }
            else if (table.Is("hdmx") || table.Is("VDMX"))
            {
                throw Bad("CTF: hdmx/VDMX мали бути відкинуті");
            }
            else if (table.Is("cvt "))
            {
                UnpackCvt(table, s0);
                loadTable = false;
            }
            if (loadTable)
            {
                LoadTable(table, s0);
                if (table.Is("head"))
                {
                    // checkSumAdjustment обнуляється — його порахуємо наприкінці.
                    if (table.BufSize < 12)
                        throw Bad("CTF: зламана head");
                    for (int i = 8; i < 12; i++)
                        table.Buf![i] = 0;
                }
            }
        }
        if (glyf != null && loca == null)
        {
            loca = new SfntTable("loca"u8.ToArray());
            tables.Add(loca);
        }
        if (maxp == null)
            throw Bad("CTF: немає maxp");
        if (head == null)
            throw Bad("CTF: немає head");
        if (hmtx == null)
            throw Bad("CTF: немає hmtx");

        // TTFParseHead: indexToLocFormat за зсувом 50.
        if (head.BufSize < 52)
            throw Bad("CTF: коротка head");
        short indexToLocFormat = unchecked((short)((head.Buf![50] << 8) | head.Buf[51]));

        var maxpData = ParseMaxp(maxp);
        if (glyf != null)
        {
            isTtf = true;
            PopulateGlyfAndLoca(glyf, loca!, indexToLocFormat, maxpData, streams);
        }
        return tables;
    }

    /// TTFParseMaxp.
    private static MaxpData ParseMaxp(SfntTable maxp)
    {
        var s = new ByteStream(maxp.Buf!.Length == maxp.BufSize ? maxp.Buf : maxp.Buf.AsSpan(0, (int)maxp.BufSize).ToArray());
        uint version = s.ReadU32();
        ushort numGlyphs = s.ReadU16();
        ushort maxPoints = 0, maxContours = 0, maxSizeOfInstructions = 0;
        if (version == 0x00010000)
        {
            maxPoints = s.ReadU16();
            maxContours = s.ReadU16();
            s.ReadU16(); // maxComponentPoints
            s.ReadU16(); // maxComponentContours
            s.ReadU16(); // maxZones
            s.ReadU16(); // maxTwilightPoints
            s.ReadU16(); // maxStorage
            s.ReadU16(); // maxFunctionDefs
            s.ReadU16(); // maxInstructionDefs
            s.ReadU16(); // maxStackElements
            maxSizeOfInstructions = s.ReadU16();
            s.ReadU16(); // maxComponentElements
            s.ReadU16(); // maxComponentDepth
        }
        return new MaxpData(numGlyphs, maxPoints, maxContours, maxSizeOfInstructions);
    }

    /// loadTableFromStream: таблиця як є з блока 0.
    private static void LoadTable(SfntTable table, ByteStream s)
    {
        s.Seek(table.Offset);
        uint length = table.BufSize;
        if (length > s.Size || s.Pos > s.Size - length)
            throw Bad("CTF: таблиця за межами");
        table.Buf = new byte[length];
        Array.Copy(s.Buf, (long)s.Pos, table.Buf, 0, length);
        s.Pos += length;
    }

    /// unpackCVT: cvt у CTF — кількість значень і дельти між ними.
    private static void UnpackCvt(SfntTable table, ByteStream s)
    {
        s.Seek(table.Offset);
        uint tableLength = s.ReadU16();
        // кожне значення займає щонайменше байт
        if (tableLength > s.Size - s.Pos)
            throw Bad("CTF: зламана cvt");
        var output = ByteStream.ForWriting(tableLength * 2);
        short lastValue = 0;
        for (uint i = 0; i < tableLength; i++)
        {
            // _ucvt_rdVal
            byte code = s.ReadU8();
            int value;
            if (code >= 248)
                value = 238 * (code - 247) + s.ReadU8();
            else if (code >= 239)
                value = -(238 * (code - 239) + s.ReadU8());
            else if (code == 238)
                value = s.ReadS16();
            else
                value = code;
            lastValue = unchecked((short)(lastValue + value)); // переповнення тут — задумане
            output.WriteS16(lastValue);
        }
        table.Buf = output.ToArray();
        table.BufSize = output.Size;
    }

    /// read255UShort (http://www.w3.org/Submission/MTX/#id_255USHORT).
    private static ushort Read255UShort(ByteStream s)
    {
        byte code = s.ReadU8();
        switch (code)
        {
            case 253:
                return s.ReadU16();
            case 255:
                return (ushort)(253 + s.ReadU8());
            case 254:
                return (ushort)(506 + s.ReadU8());
            default:
                return code;
        }
    }

    /// read255Short (http://www.w3.org/Submission/MTX/#id_255SHORT) — як у libeot:
    /// після 250 (знак мінус) код 253 вже не означає «два байти».
    private static short Read255Short(ByteStream s)
    {
        byte code = s.ReadU8();
        if (code == 253)
            return s.ReadS16();
        int sign = 1;
        if (code == 250)
        {
            sign = -1;
            code = s.ReadU8();
        }
        int value = code switch
        {
            255 => 250 + s.ReadU8(),
            254 => 250 * 2 + s.ReadU8(),
            _ => code,
        };
        return unchecked((short)(value * sign));
    }

    /// decodePushInstructions: значення для PUSH з блока 1 (з hop-кодами
    /// 0xFB і 0xFC) → інструкції PUSHB/PUSHW/NPUSHB/NPUSHW.
    private static void DecodePushInstructions(ByteStream input, ByteStream output, uint pushCount)
    {
        const byte NPushB = 0x40, NPushW = 0x41, PushB = 0xB0, PushW = 0xB8;
        uint remaining = pushCount;
        bool lastIsByte = true; // _dpi_TypeRead lastRead = BYTE
        uint typeLastReadCount = 0;
        uint dataIndex = 0;
        // з трьох байтів виходить щонайбільше п'ять значень (hop-код 0xFC)
        if (3 * (ulong)pushCount > 5 * (ulong)(input.Size - input.Pos))
            throw Bad("CTF: бракує даних PUSH");
        var data = new short[pushCount];

        // _dpi_dump: накопичене — однією інструкцією.
        void Dump()
        {
            if (typeLastReadCount == 0)
                return;
            if (typeLastReadCount < 8)
            {
                output.WriteU8((byte)((lastIsByte ? PushB : PushW) | (byte)(typeLastReadCount - 1)));
            }
            else
            {
                output.WriteU8(lastIsByte ? NPushB : NPushW);
                output.WriteU8((byte)typeLastReadCount);
            }
            for (uint i = 0; i < typeLastReadCount; i++)
            {
                short value = data[dataIndex - typeLastReadCount + i];
                if (lastIsByte)
                    output.WriteU8(unchecked((byte)value));
                else
                    output.WriteS16(value);
            }
        }

        // _dpi_put: значення в чергу; інший тип або 255 у черзі — спершу Dump.
        void Put(short value)
        {
            bool isByte = value >= 0 && value < 256;
            if (isByte != lastIsByte || typeLastReadCount == 255)
            {
                Dump();
                lastIsByte = isByte;
                typeLastReadCount = 0;
            }
            data[dataIndex++] = value;
            ++typeLastReadCount;
        }

        while (remaining != 0)
        {
            byte code = input.PeekU8();
            short value, prev;
            switch (code)
            {
                case 0xFB:
                    // A B 0xFB C → A B A C A
                    if (remaining < 3)
                        throw Bad("CTF: зламаний hop-код");
                    remaining -= 3;
                    if (dataIndex < 2)
                        throw Bad("CTF: зламаний hop-код");
                    prev = data[dataIndex - 2];
                    input.ReadU8();
                    Put(prev);
                    value = Read255Short(input);
                    Put(value);
                    Put(prev);
                    break;
                case 0xFC:
                    // A B 0xFC C D → A B A C A D A
                    if (remaining < 5)
                        throw Bad("CTF: зламаний hop-код");
                    remaining -= 5;
                    if (dataIndex < 2)
                        throw Bad("CTF: зламаний hop-код");
                    prev = data[dataIndex - 2];
                    input.ReadU8();
                    Put(prev);
                    value = Read255Short(input);
                    Put(value);
                    Put(prev);
                    value = Read255Short(input);
                    Put(value);
                    Put(prev);
                    break;
                default:
                    value = Read255Short(input);
                    Put(value);
                    --remaining;
                    break;
            }
        }
        Dump();
    }

    /// _dsg_makeFlags: прапорці точки простого гліфа (без «повтору»).
    private static byte MakeFlags(short x, short y, bool onCurve, bool firstTime)
    {
        const byte FlgOnCurve = 0x01, FlgXShort = 0x02, FlgYShort = 0x04, FlgXSame = 0x10, FlgYSame = 0x20;
        byte ret = 0;
        if (onCurve)
            ret |= FlgOnCurve;
        if (!firstTime && x == 0)
        {
            ret |= FlgXSame;
        }
        else if (-256 < x && x < 0)
        {
            ret |= FlgXShort;
        }
        else if (0 <= x && x < 256)
        {
            ret |= FlgXShort;
            ret |= FlgXSame; // тут означає, що X додатний
        }
        if (!firstTime && y == 0)
        {
            ret |= FlgYSame;
        }
        else if (-256 < y && y < 0)
        {
            ret |= FlgYShort;
        }
        else if (0 <= y && y < 256)
        {
            ret |= FlgYShort;
            ret |= FlgYSame; // тут означає, що Y додатний
        }
        return ret;
    }

    /// decodeSimpleGlyph: простий гліф — кінці контурів, прапорці й трійки
    /// координат з блока 0, PUSH з блока 1, решта інструкцій з блока 2.
    private static void DecodeSimpleGlyph(short numContours, ByteStream[] streams, ByteStream output,
                                          bool calculateBoundingBox, short minX, short minY, short maxX, short maxY)
    {
        if (numContours == 0)
            return;
        var input = streams[0];
        // кожен контур займає щонайменше байт
        if (unchecked((uint)numContours) > input.Size - input.Pos)
            throw Bad("CTF: зламаний гліф");
        uint boundingBoxLocation = 0;
        output.WriteS16(numContours);
        if (calculateBoundingBox)
        {
            boundingBoxLocation = output.Pos;
            output.SkipThroughReserve(4 * sizeof(short));
            minX = short.MaxValue;
            minY = short.MaxValue;
            maxX = short.MinValue;
            maxY = short.MinValue;
        }
        else
        {
            output.WriteS16(minX);
            output.WriteS16(minY);
            output.WriteS16(maxX);
            output.WriteS16(maxY);
        }
        uint totalPoints = 0;
        for (uint i = 0; i < (uint)numContours; i++)
        {
            if (i == 0)
                totalPoints = 1;
            totalPoints += Read255UShort(input);
            output.WriteS16(unchecked((short)(totalPoints - 1)));
        }
        // кожна точка має байт прапорців
        if (totalPoints > input.Size - input.Pos)
            throw Bad("CTF: зламаний гліф");
        var flags = new byte[totalPoints];
        var xCoords = new short[totalPoints];
        var yCoords = new short[totalPoints];
        for (uint i = 0; i < totalPoints; i++)
            flags[i] = input.ReadU8();
        int currX = 0, currY = 0;
        for (uint i = 0; i < totalPoints; i++)
        {
            var enc = TripletEncodings[flags[i] & 0x7F];
            uint moreBytes = (uint)enc.ByteCount - 1;
            if ((long)input.Pos + moreBytes > input.Size)
                throw Bad("CTF: зламаний гліф");
            // readNBits: спершу xBits, потім yBits, старший біт першим.
            int totalBits = 8 * (int)moreBytes;
            if (enc.XBits + enc.YBits != totalBits)
                throw Bad("CTF: трійка не на межі байта");
            ulong packed = 0;
            for (uint j = 0; j < moreBytes; j++)
                packed = (packed << 8) | input.Buf[input.Pos + j];
            uint dx = (uint)((packed >> (totalBits - enc.XBits)) & ((1UL << enc.XBits) - 1));
            uint dy = (uint)((packed >> (totalBits - enc.XBits - enc.YBits)) & ((1UL << enc.YBits) - 1));
            input.Skip(moreBytes);
            xCoords[i] = unchecked((short)(enc.XSign * (int)(dx + (uint)enc.DeltaX)));
            currX += xCoords[i];
            yCoords[i] = unchecked((short)(enc.YSign * (int)(dy + (uint)enc.DeltaY)));
            currY += yCoords[i];
            // координати гліфа — int16
            if (currX < short.MinValue || currX > short.MaxValue || currY < short.MinValue || currY > short.MaxValue)
                throw Bad("CTF: координата за межами int16");
            minX = Math.Min(minX, (short)currX);
            maxX = Math.Max(maxX, (short)currX);
            minY = Math.Min(minY, (short)currY);
            maxY = Math.Max(maxY, (short)currY);
        }
        // Координати відомі, але спершу — інструкції.
        uint codeSizeLocation = output.Pos;
        output.SkipThroughReserve(sizeof(ushort));
        ushort pushCount = Read255UShort(input);
        DecodePushInstructions(streams[1], output, pushCount);
        ushort codeSize = Read255UShort(input);
        ByteStream.Copy(streams[2], output, codeSize);
        uint unpackedCodeSize = output.Pos - (codeSizeLocation + sizeof(ushort));
        // довжина інструкцій гліфа — uint16
        if (unpackedCodeSize > ushort.MaxValue)
            throw Bad("CTF: завеликі інструкції гліфа");
        for (uint i = 0; i < totalPoints; i++)
            output.WriteU8(MakeFlags(xCoords[i], yCoords[i], (flags[i] & 0x80) == 0, i == 0));
        for (uint i = 0; i < totalPoints; i++)
        {
            short x = xCoords[i];
            if (i == 0 || x != 0)
            {
                if (-256 < x && x < 0)
                    x = (short)-x;
                if (0 <= x && x < 256)
                    output.WriteU8((byte)x);
                else
                    output.WriteS16(x);
            }
        }
        for (uint i = 0; i < totalPoints; i++)
        {
            short y = yCoords[i];
            if (i == 0 || y != 0)
            {
                if (-256 < y && y < 0)
                    y = (short)-y;
                if (0 <= y && y < 256)
                    output.WriteU8((byte)y);
                else
                    output.WriteS16(y);
            }
        }
        uint currPos = output.Pos;
        output.SeekThroughReserve(codeSizeLocation);
        output.WriteU16((ushort)unpackedCodeSize);
        output.SeekThroughReserve(currPos);
        if (calculateBoundingBox)
        {
            uint endPos = output.Pos;
            output.SeekThroughReserve(boundingBoxLocation);
            output.WriteS16(minX);
            output.WriteS16(minY);
            output.WriteS16(maxX);
            output.WriteS16(maxY);
            output.SeekThroughReserve(endPos);
        }
    }

    /// decodeCompositeGlyph: складений гліф переходить майже як є; інструкції
    /// (якщо є) — як у простого гліфа, з блоків 1 і 2.
    private static void DecodeCompositeGlyph(ByteStream[] streams, ByteStream output)
    {
        const ushort FlgArgsWords = 0x1, FlgHaveScale = 0x8, FlgMoreComponents = 0x20,
                     FlgHaveXyScale = 0x40, FlgHave2By2 = 0x80, FlgHaveInstr = 0x100;
        var input = streams[0];
        output.WriteS16(-1);
        short minX = input.ReadS16();
        short minY = input.ReadS16();
        short maxX = input.ReadS16();
        short maxY = input.ReadS16();
        output.WriteS16(minX);
        output.WriteS16(minY);
        output.WriteS16(maxX);
        output.WriteS16(maxY);
        ushort flags;
        do
        {
            flags = input.ReadU16();
            output.WriteU16(flags);
            ByteStream.Copy(input, output, 2); // номер гліфа
            uint argsLength = (flags & FlgArgsWords) != 0 ? 4u : 2u;
            ByteStream.Copy(input, output, argsLength);
            uint transformBytes = 0;
            if ((flags & FlgHave2By2) != 0)
                transformBytes = 8;
            else if ((flags & FlgHaveXyScale) != 0)
                transformBytes = 4;
            else if ((flags & FlgHaveScale) != 0)
                transformBytes = 2;
            ByteStream.Copy(input, output, transformBytes);
        } while ((flags & FlgMoreComponents) != 0);
        if ((flags & FlgHaveInstr) != 0)
        {
            uint numInstrLocation = output.Pos;
            output.SkipThroughReserve(sizeof(ushort));
            ushort pushCount = Read255UShort(input);
            DecodePushInstructions(streams[1], output, pushCount);
            ushort codeSize = Read255UShort(input);
            ByteStream.Copy(streams[2], output, codeSize);
            uint numInstr = output.Pos - (numInstrLocation + sizeof(ushort));
            if (numInstr > ushort.MaxValue)
                throw Bad("CTF: завеликі інструкції гліфа");
            uint currPos = output.Pos;
            output.SeekThroughReserve(numInstrLocation);
            output.WriteU16((ushort)numInstr);
            output.SeekThroughReserve(currPos);
        }
    }

    /// decodeGlyph: від'ємна кількість контурів — складений гліф; 0x7FFF —
    /// простий з готовою рамкою; інакше рамку рахуємо самі.
    private static void DecodeGlyph(ByteStream[] streams, ByteStream output)
    {
        var input = streams[0];
        short numContours = input.ReadS16();
        if (numContours < 0)
        {
            DecodeCompositeGlyph(streams, output);
            return;
        }
        short xMin = 0, yMin = 0, xMax = 0, yMax = 0;
        bool calculateBoundingBox = false;
        if (numContours == 0x7FFF)
        {
            numContours = input.ReadS16();
            xMin = input.ReadS16();
            yMin = input.ReadS16();
            xMax = input.ReadS16();
            yMax = input.ReadS16();
        }
        else
        {
            calculateBoundingBox = true;
        }
        DecodeSimpleGlyph(numContours, streams, output, calculateBoundingBox, xMin, yMin, xMax, yMax);
    }

    /// populateGlyfAndLoca: усі гліфи підряд, кожен вирівняний на 2 байти,
    /// і loca до них (коротка чи довга — за indexToLocFormat у head).
    private static void PopulateGlyfAndLoca(SfntTable glyf, SfntTable loca, short indexToLocFormat,
                                            MaxpData maxp, ByteStream[] streams)
    {
        streams[0].Seek(glyf.Offset);
        streams[1].Pos = 0;
        streams[2].Pos = 0;
        uint maxSimpleGlyphSize = 10 + 2 * (uint)maxp.MaxContours + 2 + maxp.MaxSizeOfInstructions + (uint)maxp.MaxPoints * 5;
        uint maxCompoundGlyphSize = 26 + (uint)maxp.MaxSizeOfInstructions;
        uint maxGlyphSize = Math.Max(maxSimpleGlyphSize, maxCompoundGlyphSize);
        ulong maxTableSize = (ulong)maxp.NumGlyphs * maxGlyphSize;
        if (maxTableSize > uint.MaxValue)
            throw Bad("CTF: завеликий glyf");
        // жоден байт входу не дає більше п'яти байтів glyf: байт прапорців точки —
        // прапорець і дві координати, а hop-код із двома значеннями — п'ять значень
        ulong maxFromInput = 5 * ((ulong)streams[0].Size + streams[1].Size + streams[2].Size);
        if (maxTableSize > maxFromInput)
            maxTableSize = maxFromInput;
        var glyfOut = ByteStream.ForWriting((uint)maxTableSize);
        bool shortLoca = indexToLocFormat == 0;
        var locaOut = ByteStream.ForWriting((shortLoca ? 2u : 4u) * ((uint)maxp.NumGlyphs + 1));
        if (shortLoca)
            locaOut.WriteU16(0);
        else
            locaOut.WriteU32(0);
        for (uint i = 0; i < maxp.NumGlyphs; i++)
        {
            DecodeGlyph(streams, glyfOut);
            if (glyfOut.Pos % 2 != 0)
                glyfOut.WriteU8(0);
            if (shortLoca)
                locaOut.WriteU16(unchecked((ushort)(glyfOut.Pos / 2)));
            else
                locaOut.WriteU32(glyfOut.Pos);
        }
        glyf.Buf = glyfOut.Buf;
        glyf.BufSize = glyfOut.Size;
        loca.Buf = locaOut.Buf;
        loca.BufSize = locaOut.Size;
    }

    // -------------------------------------------------------------------------
    //  Збирання sfnt (ctf/SFNTContainer.c: dumpContainer)
    // -------------------------------------------------------------------------

    /// dumpContainer: заголовок, каталог (у порядку таблиць, без сортування),
    /// таблиці з вирівнюванням на 4 байти, контрольні суми і
    /// checkSumAdjustment = 0xB1B0AFBA − сума всього файла.
    private static byte[] DumpContainer(List<SfntTable> tables, bool isTtf)
    {
        uint numTables = (uint)tables.Count;
        uint requiredSize = 12 + 16 * numTables;
        foreach (var table in tables)
            requiredSize += (table.BufSize + 3) / 4 * 4;
        var s = ByteStream.ForWriting(requiredSize);

        // _writeOffsetTable
        uint maxPower = 1, log2 = 0;
        for (uint n = numTables; n > 1; n /= 2)
        {
            maxPower *= 2;
            log2++;
        }
        ushort searchRange = unchecked((ushort)(maxPower * 16));
        s.WriteU32(isTtf ? 0x00010000u : 0x4F54544Fu); // TrueType або 'OTTO'
        s.WriteU16(unchecked((ushort)numTables));
        s.WriteU16(searchRange);
        s.WriteU16(unchecked((ushort)log2));
        s.WriteU16(unchecked((ushort)((ushort)numTables * 16 - searchRange)));

        uint tableDirectoryOffset = s.Pos;
        s.SkipThroughReserve(16 * numTables);
        SfntTable? head = null;
        uint checksum = 0;
        foreach (var table in tables)
        {
            if (table.Is("head"))
                head = table;
            // _writeTblCheckingSum: дані по 4 байти, хвіст доповнений нулями.
            table.Checksum = 0;
            table.Offset = s.Pos;
            if (table.Buf == null && table.BufSize != 0)
                throw Bad("sfnt: таблиця без даних");
            for (uint at = 0; at < table.BufSize; at += 4)
            {
                uint chunk = ChunkU32(table.Buf!, at, table.BufSize);
                table.Checksum = unchecked(table.Checksum + chunk);
                s.WriteU32(chunk);
            }
            checksum = unchecked(checksum + table.Checksum);
        }
        if (head == null)
            throw Bad("sfnt: немає head");
        s.Seek(tableDirectoryOffset);
        // _writeTableDirectory
        foreach (var table in tables)
        {
            for (int i = 0; i < 4; i++)
                s.WriteU8(table.Tag[i]);
            s.WriteU32(table.Checksum);
            s.WriteU32(table.Offset);
            s.WriteU32(table.BufSize);
        }
        // BEcheckSum32 заголовка й каталогу
        for (uint at = 0; at < s.Pos; at += 4)
            checksum = unchecked(checksum + ChunkU32(s.Buf, at, s.Pos));
        // Загальна сума: через неї контрольна сума самої head уже не та — так і має бути.
        uint finalChecksum = unchecked(0xB1B0AFBA - checksum);
        s.Seek(head.Offset + 8);
        s.WriteU32(finalChecksum);
        return s.ToArray();
    }
}
