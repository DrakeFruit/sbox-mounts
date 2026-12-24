// Copyright (c) 2026 Aliphaticus
// Licensed under the MIT License. See LICENSE in the project root.

using System.Numerics;


namespace Aliphaticus.KrakenDecoder
{
    /// <summary>
    /// Managed decoder for the entropy and LZ portion of a Kraken quantum.
    /// </summary>
    /// <remarks>
    /// The wire format and algorithms are a clean C# port of the MIT-licensed
    /// oozextract v0.5.5 Kraken implementation identified in <c>NOTICE</c>.
    /// </remarks>
    internal sealed class KrakenQuantumDecoder : IKrakenCompressedQuantumDecoder
    {
        public void Decompress(ReadOnlySpan<byte> source, Span<byte> destination)
        {
            try
            {
                var core = new KrakenQuantumCore(source, destination);
                core.Decode();
            }
            catch (ArgumentException)
            {
                throw;
            }
            catch (IndexOutOfRangeException exception)
            {
                throw new ArgumentException("The Kraken entropy quantum is malformed.", nameof(source), exception);
            }
        }
    }

    internal ref struct KrakenQuantumCore
    {
        private const int SubChunkSize = 0x20000;
        private readonly ReadOnlySpan<byte> _source;
        private readonly Span<byte> _destination;

        public KrakenQuantumCore(ReadOnlySpan<byte> source, Span<byte> destination)
        {
            _source = source;
            _destination = destination;
        }

        public void Decode()
        {
            int sourceOffset = 0;
            int destinationOffset = 0;
            while (destinationOffset < _destination.Length)
            {
                int destinationLength = Math.Min(SubChunkSize, _destination.Length - destinationOffset);
                Require(_source.Length - sourceOffset >= 3, "The entropy chunk header is truncated.");
                int header = ReadBe24(_source, sourceOffset);
                int used;
                if ((header & 0x800000) == 0)
                {
                    DecodedBytes bytes = DecodeBytes(sourceOffset, _source.Length, destinationLength);
                    Require(bytes.Data.Length == destinationLength, "The entropy chunk has an invalid decoded length.");
                    bytes.Data.CopyTo(_destination.Slice(destinationOffset));
                    used = bytes.Consumed;
                }
                else
                {
                    int compressedLength = header & 0x7FFFF;
                    int mode = (header >> 19) & 0xF;
                    sourceOffset += 3;
                    Require(compressedLength <= _source.Length - sourceOffset, "The Kraken LZ chunk is truncated.");
                    if (compressedLength < destinationLength)
                        DecodeLz(_source.Slice(sourceOffset, compressedLength), destinationOffset, destinationLength, mode);
                    else
                    {
                        Require(compressedLength == destinationLength && mode == 0,
                            "The Kraken entropy chunk has an invalid stored form.");
                        _source.Slice(sourceOffset, destinationLength).CopyTo(_destination.Slice(destinationOffset));
                    }
                    used = compressedLength;
                }

                sourceOffset += used;
                destinationOffset += destinationLength;
            }

            Require(sourceOffset == _source.Length, "The Kraken entropy quantum has trailing bytes.");
        }

        private void DecodeLz(ReadOnlySpan<byte> source, int destinationOffset, int destinationLength, int mode)
        {
            Require(mode is 0 or 1, "The Kraken LZ chunk specifies an unsupported mode.");
            Require(source.Length >= 13, "The Kraken LZ chunk is truncated.");
            int p = 0;
            if (destinationOffset == 0)
            {
                Require(destinationLength >= 8, "The initial Kraken LZ chunk is too short.");
                source[..8].CopyTo(_destination);
                p = 8;
            }

            if ((source[p] & 0x80) != 0)
            {
                Require((source[p] & 0xC0) == 0x80, "The Kraken LZ chunk has reserved flags.");
                throw new ArgumentException("The Kraken LZ excess-byte form is unsupported.", nameof(source));
            }

            DecodedBytes literals = DecodeBytesFrom(source, ref p, destinationLength);
            DecodedBytes commands = DecodeBytesFrom(source, ref p, destinationLength);
            Require(p + 3 <= source.Length, "The Kraken offset stream is truncated.");

            int offsetScale = 0;
            byte[] packedOffsets;
            byte[]? packedOffsetLowBits = null;
            if ((source[p] & 0x80) != 0)
            {
                offsetScale = source[p] - 127;
                p++;
                packedOffsets = DecodeBytesFrom(source, ref p, commands.Data.Length).Data;
                if (offsetScale != 1)
                {
                    packedOffsetLowBits = DecodeBytesFrom(source, ref p, packedOffsets.Length).Data;
                    Require(packedOffsetLowBits.Length == packedOffsets.Length, "The scaled offset stream has an invalid length.");
                }
            }
            else
            {
                packedOffsets = DecodeBytesFrom(source, ref p, commands.Data.Length).Data;
            }

            byte[] packedLengths = DecodeBytesFrom(source, ref p, destinationLength >> 2).Data;
            int[] offsets = new int[packedOffsets.Length];
            int[] lengths = new int[packedLengths.Length];
            UnpackOffsets(source[p..], packedOffsets, packedOffsetLowBits, offsetScale, packedLengths, offsets, lengths);

            int output = destinationOffset + (destinationOffset == 0 ? 8 : 0);
            int outputEnd = destinationOffset + destinationLength;
            int command = 0;
            int literal = 0;
            int length = 0;
            int offset = -8;
            int offsetIndex = 0;
            int[] recentOffsets = [0, 0, 0, -8, -8, -8, 0];

            while (command < commands.Data.Length)
            {
                int flags = commands.Data[command++];
                int literalLength = flags & 3;
                int recentIndex = flags >> 6;
                int matchLength = (flags >> 2) & 15;
                if (literalLength == 3)
                {
                    Require(length < lengths.Length, "The Kraken literal-length stream is truncated.");
                    literalLength = lengths[length++];
                }

                Require(literalLength <= literals.Data.Length - literal && literalLength <= outputEnd - output,
                    "The Kraken literal run exceeds its bounds.");
                if (mode == 0)
                    CopyLiteralsWithAdd(literals.Data.AsSpan(literal, literalLength), output, offset);
                else
                    literals.Data.AsSpan(literal, literalLength).CopyTo(_destination.Slice(output, literalLength));
                output += literalLength;
                literal += literalLength;

                recentOffsets[6] = offsetIndex < offsets.Length ? offsets[offsetIndex] : 0;
                Require(recentIndex <= 3, "The Kraken command has an invalid recent-offset index.");
                offset = recentOffsets[recentIndex + 3];
                Array.Copy(recentOffsets, recentIndex, recentOffsets, recentIndex + 1, 3);
                recentOffsets[3] = offset;
                if (recentIndex == 3)
                    offsetIndex++;

                if (matchLength == 15)
                {
                    Require(length < lengths.Length, "The Kraken match-length stream is truncated.");
                    matchLength = 14 + lengths[length++];
                }
                else
                {
                    matchLength += 2;
                }

                Require(matchLength <= outputEnd - output, "The Kraken match run exceeds its destination.");
                CopyMatch(output, offset, matchLength);
                output += matchLength;
            }

            Require(offsetIndex == offsets.Length && length == lengths.Length, "The Kraken LZ side streams were not consumed.");
            int finalLength = outputEnd - output;
            Require(finalLength == literals.Data.Length - literal, "The Kraken literal stream has an invalid final length.");
            if (mode == 0)
                CopyLiteralsWithAdd(literals.Data.AsSpan(literal), output, offset);
            else
                literals.Data.AsSpan(literal).CopyTo(_destination.Slice(output, finalLength));
        }

        private void CopyLiteralsWithAdd(ReadOnlySpan<byte> literals, int destination, int lastOffset)
        {
            Require(lastOffset < 0 && destination + lastOffset >= 0, "The Kraken literal predictor precedes the quantum.");
            for (int i = 0; i < literals.Length; i++)
                _destination[destination + i] = unchecked((byte)(literals[i] + _destination[destination + lastOffset + i]));
        }

        private void CopyMatch(int destination, int offset, int length)
        {
            Require(offset < 0 && destination + offset >= 0, "The Kraken match precedes the quantum.");
            for (int i = 0; i < length; i++)
                _destination[destination + i] = _destination[destination + offset + i];
        }

        private DecodedBytes DecodeBytesFrom(ReadOnlySpan<byte> source, ref int offset, int outputLimit)
        {
            DecodedBytes result = DecodeBytes(source, offset, source.Length, outputLimit);
            offset += result.Consumed;
            return result;
        }

        private DecodedBytes DecodeBytes(int sourceOffset, int sourceEnd, int outputLimit)
            => DecodeBytes(_source, sourceOffset, sourceEnd, outputLimit);

        private DecodedBytes DecodeBytes(ReadOnlySpan<byte> input, int sourceOffset, int sourceEnd, int outputLimit)
        {
            Require(sourceOffset + 2 <= sourceEnd, "The entropy stream is truncated.");
            int start = sourceOffset;
            int kind = (input[sourceOffset] >> 4) & 7;
            if (kind == 0)
            {
                int encodedLength;
                if (input[sourceOffset] >= 0x80)
                {
                    encodedLength = ((input[sourceOffset] << 8) | input[sourceOffset + 1]) & 0xFFF;
                    sourceOffset += 2;
                }
                else
                {
                    Require(sourceOffset + 3 <= sourceEnd, "The stored entropy stream header is truncated.");
                    encodedLength = ReadBe24(input, sourceOffset);
                    Require((encodedLength & ~0x3FFFF) == 0, "The stored entropy stream has reserved size bits.");
                    sourceOffset += 3;
                }
                Require(encodedLength <= outputLimit && encodedLength <= sourceEnd - sourceOffset,
                    "The stored entropy stream exceeds its bounds.");
                return new DecodedBytes(input.Slice(sourceOffset, encodedLength).ToArray(), sourceOffset + encodedLength - start);
            }

            int compressedLength;
            int decodedLength;
            if (input[sourceOffset] >= 0x80)
            {
                Require(sourceOffset + 3 <= sourceEnd, "The short entropy stream header is truncated.");
                int bits = ReadBe24(input, sourceOffset);
                compressedLength = bits & 0x3FF;
                decodedLength = compressedLength + ((bits >> 10) & 0x3FF) + 1;
                sourceOffset += 3;
            }
            else
            {
                Require(sourceOffset + 5 <= sourceEnd, "The entropy stream header is truncated.");
                uint bits = ReadBe32(input, sourceOffset + 1);
                compressedLength = (int)(bits & 0x3FFFF);
                decodedLength = (int)(((bits >> 18) | ((uint)input[sourceOffset] << 14)) & 0x3FFFF) + 1;
                Require(compressedLength < decodedLength, "The entropy stream has an invalid long size.");
                sourceOffset += 5;
            }
            Require(compressedLength <= sourceEnd - sourceOffset && decodedLength <= outputLimit,
                "The entropy stream exceeds its bounds.");
            ReadOnlySpan<byte> payload = input.Slice(sourceOffset, compressedLength);
            byte[] data = kind switch
            {
                2 or 4 => DecodeHuffman(payload, decodedLength, kind >> 1),
                3 => DecodeRle(payload, decodedLength),
                5 => DecodeRecursive(payload, decodedLength),
                1 => DecodeTans(payload, decodedLength),
                _ => throw new ArgumentException($"Unsupported Kraken entropy form {kind}.", nameof(input)),
            };
            Require(data.Length == decodedLength, "The entropy form decoded an unexpected length.");
            return new DecodedBytes(data, sourceOffset + compressedLength - start);
        }

        private byte[] DecodeRle(ReadOnlySpan<byte> source, int outputLength)
        {
            Require(source.Length != 0, "The RLE stream is empty.");
            if (source.Length == 1)
            {
                byte[] filled = new byte[outputLength];
                filled.AsSpan().Fill(source[0]);
                return filled;
            }
            byte[] commands;
            int front;
            if (source[0] != 0)
            {
                DecodedBytes prefix = DecodeBytes(source, 0, source.Length, int.MaxValue);
                Require(prefix.Consumed > 0 && prefix.Consumed <= source.Length, "The compressed RLE prefix is invalid.");
                commands = new byte[prefix.Data.Length + source.Length - prefix.Consumed];
                prefix.Data.AsSpan().CopyTo(commands);
                source[prefix.Consumed..].CopyTo(commands.AsSpan(prefix.Data.Length));
                front = 0;
            }
            else
            {
                commands = source.ToArray();
                front = 1;
            }

            byte[] output = new byte[outputLength];
            int back = commands.Length;
            int destination = 0;
            byte rleByte = 0;
            while (front < back)
            {
                int command = commands[--back];
                int copy;
                int repeat;
                if (command == 0 || command > 0x2F)
                {
                    copy = ~command & 15;
                    repeat = command >> 4;
                }
                else if (command >= 0x10)
                {
                    Require(back >= front + 1, "The RLE command is truncated.");
                    int data = ReadLe16(commands, back - 1) - 4096;
                    back--;
                    copy = data & 63;
                    repeat = data >> 6;
                }
                else if (command == 1)
                {
                    Require(front < back, "The RLE value is truncated.");
                    rleByte = commands[front++];
                    continue;
                }
                else if (command >= 9)
                {
                    Require(back >= front + 1, "The RLE command is truncated.");
                    repeat = (ReadLe16(commands, back - 1) - 0x8FF) * 128;
                    back--;
                    copy = 0;
                }
                else
                {
                    Require(back >= front + 1, "The RLE command is truncated.");
                    copy = (ReadLe16(commands, back - 1) - 511) * 64;
                    back--;
                    repeat = 0;
                }
                Require(copy >= 0 && repeat >= 0 && copy <= back - front && copy + repeat <= output.Length - destination,
                    "The RLE run exceeds its bounds.");
                commands.AsSpan(front, copy).CopyTo(output.AsSpan(destination));
                front += copy;
                destination += copy;
                output.AsSpan(destination, repeat).Fill(rleByte);
                destination += repeat;
            }
            Require(front == back && destination == output.Length, "The RLE stream does not fill its output.");
            return output;
        }

        private byte[] DecodeRecursive(ReadOnlySpan<byte> source, int outputLength)
        {
            Require(source.Length >= 6, "The recursive entropy stream is truncated.");
            int count = source[0] & 0x7F;
            // Retail streams use more than the two children accepted by older oozextract builds.
            // The count is still bounded by the seven-bit field and by exact source/output consumption.
            Require(count <= 0x7F, "The recursive entropy stream has an invalid child count.");
            if ((source[0] & 0x80) != 0)
                return DecodeMultiArray(source, outputLength);

            int sourceOffset = 1;
            byte[] output = new byte[outputLength];
            int outputOffset = 0;
            for (int i = 0; i < count; i++)
            {
                DecodedBytes child = DecodeBytes(source, sourceOffset, source.Length, output.Length - outputOffset);
                child.Data.CopyTo(output.AsSpan(outputOffset));
                outputOffset += child.Data.Length;
                sourceOffset += child.Consumed;
            }
            Require(outputOffset == output.Length && sourceOffset == source.Length,
                "The recursive entropy stream does not fill its output.");
            return output;
        }

        private byte[] DecodeMultiArray(ReadOnlySpan<byte> source, int outputLength)
        {
            Require(source.Length >= 4, "The recursive multi-array entropy stream is truncated.");
            Require((source[0] & 0x80) != 0, "The recursive multi-array entropy stream has invalid flags.");

            int sourceOffset = 1;
            int arrayCount = source[0] & 0x3F;
            if (arrayCount == 0)
            {
                DecodedBytes child = DecodeBytes(source, sourceOffset, source.Length, outputLength);
                Require(child.Data.Length == outputLength && child.Consumed == source.Length - sourceOffset,
                    "The recursive multi-array entropy stream does not fill its output.");
                return child.Data;
            }

            byte[][] entropyArrays = new byte[arrayCount][];
            int[] entropyOffsets = new int[arrayCount];
            int totalEntropyLength = 0;
            for (int i = 0; i < arrayCount; i++)
            {
                DecodedBytes child = DecodeBytes(source, sourceOffset, source.Length, int.MaxValue);
                entropyArrays[i] = child.Data;
                totalEntropyLength = checked(totalEntropyLength + child.Data.Length);
                sourceOffset += child.Consumed;
            }

            Require(sourceOffset + 3 <= source.Length, "The recursive multi-array interval header is truncated.");
            int intervalFlags = ReadLe16(source, sourceOffset);
            sourceOffset += 2;

            // The next entropy header gives the number of interval indexes without consuming it.
            int indexCount = DecodeBytes(source, sourceOffset, source.Length, totalEntropyLength).Data.Length;
            Require(indexCount >= 1, "The recursive multi-array index stream is empty.");
            int lengthCount = checked(indexCount - 1);

            byte[] intervalIndexes;
            byte[] intervalLengthBits;
            if ((intervalFlags & 0x8000) != 0)
            {
                DecodedBytes packed = DecodeBytes(source, sourceOffset, source.Length, indexCount);
                Require(packed.Data.Length == indexCount, "The recursive multi-array packed index stream has an invalid length.");
                sourceOffset += packed.Consumed;
                intervalIndexes = new byte[indexCount];
                intervalLengthBits = new byte[indexCount];
                for (int i = 0; i < indexCount; i++)
                {
                    intervalLengthBits[i] = (byte)(packed.Data[i] >> 4);
                    intervalIndexes[i] = (byte)(packed.Data[i] & 0xF);
                }
                lengthCount = indexCount;
            }
            else
            {
                DecodedBytes indexes = DecodeBytes(source, sourceOffset, source.Length, indexCount);
                Require(indexes.Data.Length == indexCount, "The recursive multi-array index stream has an invalid length.");
                sourceOffset += indexes.Consumed;
                intervalIndexes = indexes.Data;

                DecodedBytes lengths = DecodeBytes(source, sourceOffset, source.Length, lengthCount);
                Require(lengths.Data.Length == lengthCount, "The recursive multi-array length stream has an invalid length.");
                sourceOffset += lengths.Consumed;
                intervalLengthBits = lengths.Data;
                for (int i = 0; i < intervalLengthBits.Length; i++)
                    Require(intervalLengthBits[i] <= 16, "The recursive multi-array interval width is invalid.");
            }

            int variableBitsLength = intervalFlags & 0x3FFF;
            Require(variableBitsLength <= source.Length - sourceOffset,
                "The recursive multi-array variable-bit stream is truncated.");
            int variableBitsEnd = sourceOffset + variableBitsLength;
            uint[] intervals = DecodeMultiArrayIntervals(source, sourceOffset, variableBitsEnd, intervalLengthBits, lengthCount);

            Require(intervalIndexes[^1] == 0, "The recursive multi-array index stream has no terminator.");
            var output = new byte[outputLength];
            int outputOffset = 0;
            int index = 0;
            int length = 0;
            while (true)
            {
                Require(index < intervalIndexes.Length, "The recursive multi-array index stream is truncated.");
                int arrayIndex = intervalIndexes[index++];
                if (arrayIndex == 0)
                    break;

                Require(arrayIndex <= entropyArrays.Length && length < intervals.Length,
                    "The recursive multi-array interval is invalid.");
                int count = checked((int)intervals[length++]);
                int sourceIndex = arrayIndex - 1;
                int arrayOffset = entropyOffsets[sourceIndex];
                Require(count <= entropyArrays[sourceIndex].Length - arrayOffset && count <= output.Length - outputOffset,
                    "The recursive multi-array interval exceeds its bounds.");
                entropyArrays[sourceIndex].AsSpan(arrayOffset, count).CopyTo(output.AsSpan(outputOffset, count));
                entropyOffsets[sourceIndex] += count;
                outputOffset += count;
            }

            if ((intervalFlags & 0x8000) != 0)
                length++;
            Require(index == intervalIndexes.Length && length == lengthCount && outputOffset == output.Length,
                "The recursive multi-array entropy stream does not fill its output.");
            for (int i = 0; i < entropyArrays.Length; i++)
                Require(entropyOffsets[i] == entropyArrays[i].Length, "The recursive multi-array entropy data has trailing bytes.");
            Require(variableBitsEnd == source.Length, "The recursive multi-array entropy stream has trailing bytes.");
            return output;
        }

        private static uint[] DecodeMultiArrayIntervals(ReadOnlySpan<byte> source, int start, int end,
            ReadOnlySpan<byte> widths, int count)
        {
            Require(widths.Length >= count, "The recursive multi-array interval widths are truncated.");
            uint[] result = new uint[count];
            int forward = start;
            int backward = end;
            uint forwardBits = 0;
            uint backwardBits = 0;
            int forwardBitPosition = 24;
            int backwardBitPosition = 24;
            for (int i = 0; i + 1 < count; i += 2)
            {
                Require(forward < source.Length && backward >= 4, "The recursive multi-array variable bits are truncated.");
                forwardBits |= ReadBeUpTo4(source, forward) >> (24 - forwardBitPosition);
                forward += (forwardBitPosition + 7) >> 3;
                backwardBits |= ReadLe32(source, backward - 4) >> (24 - backwardBitPosition);
                backward -= (backwardBitPosition + 7) >> 3;

                int forwardWidth = widths[i];
                int backwardWidth = widths[i + 1];
                forwardBits = BitOperations.RotateLeft(forwardBits | 1, forwardWidth);
                backwardBits = BitOperations.RotateLeft(backwardBits | 1, backwardWidth);
                forwardBitPosition += forwardWidth - 8 * ((forwardBitPosition + 7) >> 3);
                backwardBitPosition += backwardWidth - 8 * ((backwardBitPosition + 7) >> 3);
                uint forwardMask = (1u << forwardWidth) - 1;
                uint backwardMask = (1u << backwardWidth) - 1;
                result[i] = forwardBits & forwardMask;
                result[i + 1] = backwardBits & backwardMask;
                forwardBits &= ~forwardMask;
                backwardBits &= ~backwardMask;
            }
            if ((count & 1) != 0)
            {
                Require(forward < source.Length, "The recursive multi-array variable bits are truncated.");
                forwardBits |= ReadBeUpTo4(source, forward) >> (24 - forwardBitPosition);
                int width = widths[count - 1];
                forwardBits = BitOperations.RotateLeft(forwardBits | 1, width);
                result[count - 1] = forwardBits & ((1u << width) - 1);
            }
            return result;
        }

        private static byte[] DecodeTans(ReadOnlySpan<byte> source, int outputLength)
        {
            Require(source.Length >= 8 && outputLength >= 5, "The tANS stream is truncated.");
            var bits = new BitReader(source, 0, source.Length, false);
            bits.Refill();
            Require(!bits.ReadBitNoRefill(), "The tANS stream has reserved flags.");
            int lBits = bits.ReadBitsNoRefill(2) + 8;
            TansData table = ReadTansTable(ref bits, lBits);
            int sourceOffset = bits.CurrentOffset;
            Require(sourceOffset < source.Length, "The tANS states are truncated.");
            TansEntry[] lookup = BuildTansLookup(table, lBits);
            int mask = (1 << lBits) - 1;
            Require(sourceOffset + 4 <= source.Length && source.Length >= 4, "The tANS state words are truncated.");
            uint forwardBits = ReadLe32(source, sourceOffset);
            sourceOffset += 4;
            int backwardOffset = source.Length - 4;
            uint backwardBits = ReadBe32(source, backwardOffset);
            int forwardBitPosition = 32;
            int backwardBitPosition = 32;
            int[] state = new int[5];
            state[0] = (int)(forwardBits & (uint)mask); forwardBits >>= lBits; forwardBitPosition -= lBits;
            state[1] = (int)(backwardBits & (uint)mask); backwardBits >>= lBits; backwardBitPosition -= lBits;
            state[2] = (int)(forwardBits & (uint)mask); forwardBits >>= lBits; forwardBitPosition -= lBits;
            state[3] = (int)(backwardBits & (uint)mask); backwardBits >>= lBits; backwardBitPosition -= lBits;
            Require(sourceOffset + 4 <= source.Length, "The tANS final state is truncated.");
            forwardBits |= ReadLe32(source, sourceOffset) << forwardBitPosition;
            sourceOffset += (31 - forwardBitPosition) >> 3;
            forwardBitPosition |= 24;
            state[4] = (int)(forwardBits & (uint)mask); forwardBits >>= lBits; forwardBitPosition -= lBits;

            int forward = sourceOffset - (forwardBitPosition >> 3);
            forwardBitPosition &= 7;
            int backward = backwardOffset + (backwardBitPosition >> 3);
            backwardBitPosition &= 7;
            byte[] output = new byte[outputLength];
            int outputOffset = 0;
            int outputEnd = outputLength - 5;
            for (int step = 0; outputOffset < outputEnd; step = (step + 1) % 10)
            {
                if (step < 5)
                {
                    if ((step & 1) == 0)
                    {
                        // The two tANS bit streams are permitted to overlap.  At their
                        // meeting point the 32-bit look-ahead can therefore extend past
                        // the physical end of the entropy payload; only the available
                        // low-order bytes are meaningful and the rest are zero padding.
                        Require(forward <= source.Length, "The forward tANS bits are truncated.");
                        forwardBits |= ReadLeUpTo4(source, forward) << forwardBitPosition;
                        forward += (31 - forwardBitPosition) >> 3;
                        forwardBitPosition |= 24;
                    }
                    DecodeTansSymbol(lookup, state, step, ref forwardBits, ref forwardBitPosition, output, ref outputOffset);
                }
                else
                {
                    if ((step & 1) == 1)
                    {
                        Require(backward > 0, "The reverse tANS bits are truncated.");
                        backwardBits |= ReadBeUpTo4EndingAt(source, backward) << backwardBitPosition;
                        backward -= (31 - backwardBitPosition) >> 3;
                        backwardBitPosition |= 24;
                    }
                    DecodeTansSymbol(lookup, state, step - 5, ref backwardBits, ref backwardBitPosition, output, ref outputOffset);
                }
            }
            Require(backward + (forwardBitPosition >> 3) + (backwardBitPosition >> 3) == forward,
                "The tANS bit streams do not meet.");
            for (int i = 0; i < state.Length; i++)
            {
                Require((uint)state[i] <= 0xFF, "The tANS final state is invalid.");
                output[outputEnd + i] = (byte)state[i];
            }
            return output;
        }

        private static void DecodeTansSymbol(TansEntry[] lookup, int[] state, int stateIndex,
            ref uint bits, ref int bitPosition, byte[] output, ref int outputOffset)
        {
            Require((uint)state[stateIndex] < (uint)lookup.Length, "The tANS state is invalid.");
            TansEntry entry = lookup[state[stateIndex]];
            output[outputOffset++] = entry.Symbol;
            bitPosition -= entry.Bits;
            state[stateIndex] = (int)((bits & entry.Mask) + entry.Base);
            bits >>= entry.Bits;
        }

        private static TansData ReadTansTable(ref BitReader bits, int lBits)
        {
            bits.Refill();
            var singles = new List<byte>();
            var weights = new List<uint>();
            if (bits.ReadBitNoRefill())
            {
                int q = bits.ReadBitsNoRefill(3);
                int number = bits.ReadBitsNoRefill(8) + 1;
                Require(number >= 2, "The tANS table has too few symbols.");
                int fluff = bits.ReadFluff(number);
                var rice = new BitReader2(bits.Source, bits.RiceOffset, bits.RiceBitOffset);
                byte[] riceValues = new byte[number + fluff];
                DecodeRiceLengths(ref rice, riceValues);
                bits.ResetFrom(ref rice);
                HuffRange[] ranges = ConvertToRanges(number, fluff, riceValues, ref bits);
                bits.Refill();
                int total = 0;
                int average = 6;
                int riceIndex = 0;
                foreach (HuffRange range in ranges)
                {
                    int symbol = range.Symbol;
                    for (int i = 0; i < range.Count; i++)
                    {
                        bits.Refill();
                        int extra = riceValues[riceIndex++] + q;
                        Require(extra <= 15, "The tANS weight width is invalid.");
                        int value = bits.ReadBitsNoRefillZero(extra) + (1 << extra) - (1 << q);
                        int quarter = average >> 2;
                        int limit = 2 * quarter;
                        if (value <= limit)
                            value = quarter + ((value >> 1) ^ -(value & 1));
                        if (limit > value) limit = value;
                        value++;
                        average += limit - quarter;
                        if (value == 1) singles.Add((byte)symbol);
                        else weights.Add(((uint)symbol << 16) | (uint)value);
                        total += value;
                        symbol++;
                    }
                }
                Require(total == (1 << lBits), "The tANS weights do not sum to the table size.");
            }
            else
            {
                int count = bits.ReadBitsNoRefill(3) + 1;
                int bitsPerSymbol = BitOperations.Log2((uint)lBits) + 1;
                int maxDeltaBits = bits.ReadBitsNoRefill(bitsPerSymbol);
                Require(maxDeltaBits > 0 && maxDeltaBits <= 15 && maxDeltaBits <= lBits, "The tANS delta width is invalid.");
                bool[] seen = new bool[256];
                int weight = 0;
                int total = 0;
                for (int i = 0; i < count; i++)
                {
                    bits.Refill();
                    int symbol = bits.ReadBitsNoRefill(8);
                    Require(!seen[symbol], "The tANS table repeats a symbol.");
                    seen[symbol] = true;
                    weight += bits.ReadBitsNoRefill(maxDeltaBits);
                    Require(weight != 0, "The tANS weight is zero.");
                    if (weight == 1) singles.Add((byte)symbol);
                    else weights.Add(((uint)symbol << 16) | (uint)weight);
                    total += weight;
                }
                bits.Refill();
                int finalSymbol = bits.ReadBitsNoRefill(8);
                Require(!seen[finalSymbol] && (1 << lBits) - total >= weight && (1 << lBits) - total > 1,
                    "The tANS final weight is invalid.");
                weights.Add(((uint)finalSymbol << 16) | (uint)((1 << lBits) - total));
                singles.Sort();
                weights.Sort();
            }
            return new TansData(singles.ToArray(), weights.ToArray());
        }

        private static TansEntry[] BuildTansLookup(TansData data, int lBits)
        {
            int length = 1 << lBits;
            int singles = data.Singles.Length;
            int remaining = length - singles;
            Require(remaining >= 0, "The tANS single-symbol count is invalid.");
            int[] pointers = new int[4];
            int quarter = remaining >> 2;
            int current = quarter + ((remaining & 3) > 0 ? 1 : 0);
            pointers[1] = current;
            current += quarter + ((remaining & 3) > 1 ? 1 : 0);
            pointers[2] = current;
            current += quarter + ((remaining & 3) > 2 ? 1 : 0);
            pointers[3] = current;
            var lookup = new TansEntry[length];
            for (int i = 0; i < singles; i++)
                lookup[remaining + i] = new TansEntry((1u << lBits) - 1, (ushort)0, (byte)lBits, data.Singles[i]);
            int sum = 0;
            foreach (uint packed in data.Weights)
            {
                int weight = (int)(packed & 0xFFFF);
                int symbol = (int)(packed >> 16);
                Require(weight > 0, "The tANS weight is invalid.");
                if (weight > 4)
                {
                    int symbolBits = BitOperations.Log2((uint)weight);
                    int bits = lBits - symbolBits;
                    var entry = new TansEntry((1u << bits) - 1, (ushort)((length - 1) & (weight << bits)), (byte)bits, (byte)symbol);
                    int increment = 1 << bits;
                    int x = (1 << (symbolBits + 1)) - weight;
                    for (int lane = 0; lane < 4; lane++)
                    {
                        int destination = pointers[lane];
                        int y = (weight + ((sum - lane - 1) & 3)) >> 2;
                        int first = Math.Min(x, y);
                        for (int i = 0; i < first; i++)
                        {
                            Require(destination < lookup.Length, "The tANS lookup overflows.");
                            lookup[destination++] = entry;
                            entry = entry with { Base = checked((ushort)(entry.Base + increment)) };
                        }
                        x -= first;
                        if (first != y)
                        {
                            bits--;
                            increment >>= 1;
                            entry = new TansEntry(entry.Mask >> 1, 0, (byte)bits, (byte)symbol);
                            for (int i = first; i < y; i++)
                            {
                                Require(destination < lookup.Length, "The tANS lookup overflows.");
                                lookup[destination++] = entry;
                                entry = entry with { Base = checked((ushort)(entry.Base + increment)) };
                            }
                            x = weight;
                        }
                        pointers[lane] = destination;
                    }
                }
                else
                {
                    uint lanes = ((1u << weight) - 1) << (sum & 3);
                    lanes |= lanes >> 4;
                    int currentWeight = weight;
                    for (int i = 0; i < weight; i++)
                    {
                        int lane = BitOperations.TrailingZeroCount(lanes);
                        lanes &= lanes - 1;
                        int destination = pointers[lane]++;
                        Require(destination < lookup.Length, "The tANS lookup overflows.");
                        int weightBits = BitOperations.Log2((uint)currentWeight);
                        int bits = lBits - weightBits;
                        lookup[destination] = new TansEntry((1u << bits) - 1, (ushort)((length - 1) & (currentWeight << bits)), (byte)bits, (byte)symbol);
                        currentWeight++;
                    }
                }
                sum += weight;
            }
            return lookup;
        }

        private readonly record struct TansData(byte[] Singles, uint[] Weights);
        private readonly record struct TansEntry(uint Mask, ushort Base, byte Bits, byte Symbol);

        private readonly record struct DecodedBytes(byte[] Data, int Consumed);

        private static int ReadBe24(ReadOnlySpan<byte> value, int offset) =>
            (value[offset] << 16) | (value[offset + 1] << 8) | value[offset + 2];

        private static uint ReadBe32(ReadOnlySpan<byte> value, int offset) =>
            ((uint)value[offset] << 24) | ((uint)value[offset + 1] << 16) | ((uint)value[offset + 2] << 8) | value[offset + 3];

        private static uint ReadBeUpTo4(ReadOnlySpan<byte> value, int offset)
        {
            Require(offset >= 0 && offset < value.Length, "The entropy bit stream is truncated.");
			uint result = 0;
            int count = Math.Min(4, value.Length - offset);
            for (int i = 0; i < count; i++)
                result |= (uint)value[offset + i] << (24 - i * 8);
            return result;
        }

        private static uint ReadBeUpTo4EndingAt(ReadOnlySpan<byte> value, int end)
        {
            Require(end > 0 && end <= value.Length, "The entropy bit stream is truncated.");
            int count = Math.Min(4, end);
            uint result = 0;
            for (int i = 0; i < count; i++)
                result = (result << 8) | value[end - count + i];
            return result;
        }

        private static int ReadLe16(ReadOnlySpan<byte> value, int offset) => value[offset] | (value[offset + 1] << 8);

        private static uint ReadLeUpTo4(ReadOnlySpan<byte> value, int offset)
        {
            Require(offset >= 0, "The entropy bit stream is truncated.");
            uint result = 0;
            int count = offset < value.Length ? Math.Min(4, value.Length - offset) : 0;
            for (int i = 0; i < count; i++)
                result |= (uint)value[offset + i] << (i * 8);
            return result;
        }

        private static int ReadLe24(ReadOnlySpan<byte> value, int offset) =>
            value[offset] | (value[offset + 1] << 8) | (value[offset + 2] << 16);

        private static void Require(bool condition, string message)
        {
            if (!condition)
                throw new ArgumentException(message);
        }

        private static byte[] DecodeHuffman(ReadOnlySpan<byte> source, int outputLength, int variant)
        {
            var bits = new BitReader(source, 0, source.Length, false);
            bits.Refill();
            int[] prefixes = [0, 0, 2, 6, 14, 30, 62, 126, 254, 510, 766, 1022];
            byte[] symbols = new byte[1280];
            int symbolCount;
            if (!bits.ReadBitNoRefill())
                symbolCount = ReadHuffmanLengthsOld(ref bits, symbols, prefixes);
            else if (!bits.ReadBitNoRefill())
                symbolCount = ReadHuffmanLengthsNew(ref bits, symbols, prefixes);
            else
                throw new ArgumentException("The Huffman table has reserved flags.", nameof(source));

            int sourceOffset = bits.CurrentOffset;
            if (symbolCount == 1)
            {
                byte[] filled = new byte[outputLength];
                filled.AsSpan().Fill(symbols[0]);
                return filled;
            }
            (byte[] lengths, byte[] values) = BuildHuffmanLookup(prefixes, symbols);
            byte[] output = new byte[outputLength];
            if (variant == 1)
            {
                Require(sourceOffset + 2 <= source.Length, "The Huffman split is truncated.");
                int split = ReadLe16(source, sourceOffset);
                sourceOffset += 2;
                int mid = sourceOffset + split;
                DecodeHuffmanStreams(source, sourceOffset, mid, source.Length, mid, output, 0, output.Length, lengths, values);
            }
            else
            {
                Require(sourceOffset + 5 <= source.Length, "The Huffman split table is truncated.");
                int half = (outputLength + 1) >> 1;
                int splitMiddle = ReadLe24(source, sourceOffset);
                sourceOffset += 3;
                int middle = sourceOffset + splitMiddle;
                Require(middle <= source.Length && sourceOffset + 2 <= source.Length && middle + 2 <= source.Length,
                    $"The Huffman split table is invalid (source={sourceOffset}, middle={middle}, length={source.Length}).");
                int leftSplit = ReadLe16(source, sourceOffset);
                sourceOffset += 2;
                int left = sourceOffset + leftSplit;
                int right = middle + 2 + ReadLe16(source, middle);
                DecodeHuffmanStreams(source, sourceOffset, left, middle, left, output, 0, half, lengths, values);
                DecodeHuffmanStreams(source, middle + 2, right, source.Length, right, output, half, output.Length, lengths, values);
            }
            return output;
        }

        private static int ReadHuffmanLengthsOld(ref BitReader bits, byte[] symbols, int[] prefixes)
        {
            if (bits.ReadBitNoRefill())
            {
                int symbol = 0;
                int count = 0;
                int average = 32;
                int forced = bits.ReadBitsNoRefill(2);
                uint threshold = 1u << (31 - (20 >> forced));
                bool skipZeros = bits.ReadBit();
                while (symbol != 256)
                {
                    if (skipZeros)
                        skipZeros = false;
                    else
                    {
                        Require((bits.Bits & 0xFF000000) != 0, "The Huffman zero run is invalid.");
                        int zeroBits = bits.LeadingZeros() + 1;
                        symbol += bits.ReadBitsNoRefill(2 * zeroBits) - 1;
                        if (symbol >= 256)
                            break;
                    }
                    bits.Refill();
                    Require((bits.Bits & 0xFF000000) != 0, "The Huffman symbol run is invalid.");
                    int runBits = bits.LeadingZeros() + 1;
                    int run = bits.ReadBitsNoRefill(2 * runBits) - 1;
                    Require(symbol + run <= 256, "The Huffman symbol run exceeds the alphabet.");
                    bits.Refill();
                    count += run;
                    while (run-- != 0)
                    {
                        Require(bits.Bits >= threshold, "The Huffman code length is invalid.");
                        int leading = bits.LeadingZeros();
                        int value = bits.ReadBitsNoRefill(leading + forced + 1) + ((leading - 1) << forced);
                        int codeLength = (-(value & 1) ^ (value >> 1)) + ((average + 2) >> 2);
                        Require(codeLength is >= 1 and <= 11, "The Huffman code length is out of range.");
                        average = codeLength + ((3 * average + 2) >> 2);
                        bits.Refill();
                        symbols[prefixes[codeLength]++] = (byte)symbol++;
                    }
                }
                Require(symbol == 256 && count >= 2, "The Huffman table is incomplete.");
                return count;
            }

            int number = bits.ReadBitsNoRefill(8);
            Require(number != 0, "The sparse Huffman table is empty.");
            if (number == 1)
            {
                symbols[0] = (byte)bits.ReadBitsNoRefill(8);
                return 1;
            }
            int codeLengthBits = bits.ReadBitsNoRefill(3);
            Require(codeLengthBits <= 4, "The sparse Huffman code-length width is invalid.");
            for (int i = 0; i < number; i++)
            {
                bits.Refill();
                byte symbol = (byte)bits.ReadBitsNoRefill(8);
                int codeLength = bits.ReadBitsNoRefillZero(codeLengthBits) + 1;
                Require(codeLength <= 11, "The sparse Huffman code length is invalid.");
                symbols[prefixes[codeLength]++] = symbol;
            }
            return number;
        }

        private static int ReadHuffmanLengthsNew(ref BitReader bits, byte[] symbols, int[] prefixes)
        {
            int forced = bits.ReadBitsNoRefill(2);
            int number = bits.ReadBitsNoRefill(8) + 1;
            int fluff = bits.ReadFluff(number);
            var rice = new BitReader2(bits.Source, bits.RiceOffset, bits.RiceBitOffset);
            byte[] lengths = new byte[number + fluff];
            DecodeRiceLengths(ref rice, lengths);
            DecodeRiceBits(ref rice, lengths.AsSpan(0, number), forced);
            bits.ResetFrom(ref rice);

            int running = 0x1E;
            for (int i = 0; i < number; i++)
            {
                int delta = lengths[i];
                delta = (~(delta & 1) + 1) ^ (delta >> 1);
                int value = delta + (running >> 2) + 1;
                Require(value is >= 1 and <= 11, "The Huffman code length is invalid.");
                lengths[i] = (byte)value;
                running += delta;
            }
            HuffRange[] ranges = ConvertToRanges(number, fluff, lengths, ref bits);
            int cursor = 0;
            foreach (HuffRange range in ranges)
            {
                int symbol = range.Symbol;
                for (int i = 0; i < range.Count; i++)
                {
                    int codeLength = lengths[cursor++];
                    symbols[prefixes[codeLength]++] = (byte)symbol++;
                }
            }
            return number;
        }

        private static (byte[] Lengths, byte[] Values) BuildHuffmanLookup(int[] prefixes, byte[] symbols)
        {
            int[] basePrefix = [0, 0, 2, 6, 14, 30, 62, 126, 254, 510, 766, 1022];
            byte[] normalLengths = new byte[2048];
            byte[] normalSymbols = new byte[2048];
            int slot = 0;
            for (int length = 1; length < 11; length++)
            {
                int start = basePrefix[length];
                int count = prefixes[length] - start;
                int step = 1 << (11 - length);
                Require(count >= 0 && slot + count * step <= 2048, "The Huffman tree is invalid.");
                for (int symbol = 0; symbol < count; symbol++)
                {
                    normalLengths.AsSpan(slot + symbol * step, step).Fill((byte)length);
                    normalSymbols.AsSpan(slot + symbol * step, step).Fill(symbols[start + symbol]);
                }
                slot += count * step;
            }
            int finalCount = prefixes[11] - basePrefix[11];
            Require(finalCount >= 0 && slot + finalCount == 2048, "The Huffman tree is incomplete.");
            for (int i = 0; i < finalCount; i++)
            {
                normalLengths[slot + i] = 11;
                normalSymbols[slot + i] = symbols[basePrefix[11] + i];
            }
            byte[] lengths = new byte[2048];
            byte[] values = new byte[2048];
            for (int i = 0; i < 2048; i++)
            {
                int reversed = Reverse11(i);
                lengths[i] = normalLengths[reversed];
                values[i] = normalSymbols[reversed];
            }
            return (lengths, values);
        }

        private static int Reverse11(int value)
        {
            int result = 0;
            for (int i = 0; i < 11; i++)
            {
                result = (result << 1) | (value & 1);
                value >>= 1;
            }
            return result;
        }

        internal static void DecodeHuffmanStreams(ReadOnlySpan<byte> input, int source, int middle, int end, int originalMiddle,
            byte[] output, int destination, int destinationEnd, byte[] lengths, byte[] values)
        {
            Require(source <= originalMiddle && originalMiddle <= middle && middle <= end,
                $"The Huffman stream boundaries are invalid ({source}, {middle}, {end}, {originalMiddle}).");
            uint sourceBits = 0, middleBits = 0, endBits = 0;
            int sourceBitPosition = 0, middleBitPosition = 0, endBitPosition = 0;
            int sourceEnd = end;
            if (sourceEnd - middle >= 4 && destinationEnd - destination >= 6)
            {
                int fastEnd = destinationEnd - 5;
                sourceEnd -= 4;
                while (destination < fastEnd && source <= middle && middle <= sourceEnd)
                {
                    sourceBits |= ReadLe32(input, source) << sourceBitPosition;
                    source += (31 - sourceBitPosition) >> 3;
                    endBits |= ReadBe32(input, sourceEnd) << endBitPosition;
                    sourceEnd -= (31 - endBitPosition) >> 3;
                    middleBits |= ReadLe32(input, middle) << middleBitPosition;
                    middle += (31 - middleBitPosition) >> 3;
                    sourceBitPosition |= 24;
                    endBitPosition |= 24;
                    middleBitPosition |= 24;
                    DecodeHuffSymbol(ref sourceBits, ref sourceBitPosition, output, ref destination, lengths, values);
                    DecodeHuffSymbol(ref endBits, ref endBitPosition, output, ref destination, lengths, values);
                    DecodeHuffSymbol(ref middleBits, ref middleBitPosition, output, ref destination, lengths, values);
                    DecodeHuffSymbol(ref sourceBits, ref sourceBitPosition, output, ref destination, lengths, values);
                    DecodeHuffSymbol(ref endBits, ref endBitPosition, output, ref destination, lengths, values);
                    DecodeHuffSymbol(ref middleBits, ref middleBitPosition, output, ref destination, lengths, values);
                }
                source -= sourceBitPosition >> 3; sourceBitPosition &= 7;
                sourceEnd += 4 + (endBitPosition >> 3); endBitPosition &= 7;
                middle -= middleBitPosition >> 3; middleBitPosition &= 7;
            }
            while (destination < destinationEnd)
            {
                if (middle - source == 1)
                    sourceBits |= (uint)input[source] << sourceBitPosition;
                else if (middle - source > 1)
                    sourceBits |= (uint)ReadLe16(input, source) << sourceBitPosition;
                DecodeHuffSymbol(ref sourceBits, ref sourceBitPosition, output, ref destination, lengths, values);
                source += (7 - sourceBitPosition) >> 3; sourceBitPosition &= 7;
                if (destination >= destinationEnd) break;
                if (sourceEnd - middle == 1)
                {
                    uint value = input[middle];
                    endBits |= value << endBitPosition;
                    middleBits |= value << middleBitPosition;
                }
                else if (sourceEnd - middle > 1)
                {
                    uint value = (uint)ReadLe16(input, sourceEnd - 2);
                    endBits |= (((value >> 8) | (value << 8)) & 0xFFFF) << endBitPosition;
                    middleBits |= (uint)ReadLe16(input, middle) << middleBitPosition;
                }
                DecodeHuffSymbol(ref endBits, ref endBitPosition, output, ref destination, lengths, values);
                sourceEnd -= (7 - endBitPosition) >> 3; endBitPosition &= 7;
                if (destination >= destinationEnd) break;
                DecodeHuffSymbol(ref middleBits, ref middleBitPosition, output, ref destination, lengths, values);
                middle += (7 - middleBitPosition) >> 3; middleBitPosition &= 7;
            }
            Require(source == originalMiddle && sourceEnd == middle,
                $"The Huffman streams did not meet ({source}, {originalMiddle}, {sourceEnd}, {middle}).");
        }

        private static void DecodeHuffSymbol(ref uint bits, ref int bitPosition, byte[] output, ref int destination, byte[] lengths, byte[] values)
        {
            int index = (int)(bits & 0x7FF);
            int length = lengths[index];
            Require(length is >= 1 and <= 11, "The Huffman lookup entry is invalid.");
            output[destination++] = values[index];
            bits >>= length;
            bitPosition -= length;
        }

        internal static void UnpackOffsets(ReadOnlySpan<byte> source, byte[] packedOffsets, byte[]? packedOffsetLowBits,
            int offsetScale, byte[] packedLengths, int[] offsets, int[] lengths)
        {
            var forward = new BitReader(source, 0, source.Length, false);
            var backward = new BackwardBitReader(source, source.Length, 0);
            forward.Refill();
            backward.Refill();
            int extendedCount = 0;
            Require(backward.Bits >= 0x2000, "The Kraken extended-length prefix is invalid.");
            int zeros = backward.LeadingZeros();
            backward.BitPosition += zeros;
            backward.Bits <<= zeros;
            backward.Refill();
            int countBits = zeros + 1;
            extendedCount = (int)(backward.Bits >> (32 - countBits)) - 1;
            backward.BitPosition += countBits;
            backward.Bits <<= countBits;
            backward.Refill();
            Require(extendedCount is >= 0 and <= 512, "The Kraken extended-length count is invalid.");

            for (int i = 0; i < offsets.Length; i++)
            {
                int command = packedOffsets[i];
                if (offsetScale == 0)
                    offsets[i] = -(i % 2 == 0 ? forward.ReadDistance(command) : backward.ReadDistance(command));
                else
                {
                    Require((command >> 3) <= 26, "The scaled Kraken offset command is invalid.");
                    int extraBits = command >> 3;
                    int distance = ((8 + (command & 7)) << extraBits) |
                                   (i % 2 == 0 ? forward.ReadMore(extraBits) : backward.ReadMore(extraBits));
                    offsets[i] = 8 - distance;
                }
            }
            if (offsetScale is not 0 and not 1)
            {
                Require(packedOffsetLowBits is not null && packedOffsetLowBits.Length == offsets.Length,
                    "The scaled Kraken offset stream is invalid.");
                for (int i = 0; i < offsets.Length; i++)
                    offsets[i] = checked(offsets[i] * offsetScale - packedOffsetLowBits![i]);
            }

            int[] extendedLengths = new int[extendedCount];
            for (int i = 0; i < extendedLengths.Length; i++)
                extendedLengths[i] = i % 2 == 0 ? forward.ReadLength() : backward.ReadLength();
            forward.RewindToUnread();
            backward.RewindToUnread();
            Require(forward.Position == backward.Position, "The Kraken offset bit streams do not meet.");
            int extended = 0;
            for (int i = 0; i < lengths.Length; i++)
            {
                int value = packedLengths[i];
                if (value == 255)
                {
                    Require(extended < extendedLengths.Length, "The Kraken extended-length stream is truncated.");
                    value = checked(extendedLengths[extended++] + 255);
                }
                lengths[i] = value + 3;
            }
            Require(extended == extendedLengths.Length, "The Kraken extended-length stream has trailing values.");
        }

        private readonly record struct HuffRange(int Symbol, int Count);

        private ref struct BitReader
        {
            internal readonly ReadOnlySpan<byte> Source;
            private readonly int _end;
            internal int Position;
            internal uint Bits;
            internal int BitPosition;

            internal BitReader(ReadOnlySpan<byte> source, int position, int end, bool backwards)
            {
                if (backwards)
                    throw new ArgumentException("Use BackwardBitReader for reverse streams.", nameof(backwards));
                Source = source;
                Position = position;
                _end = end;
                Bits = 0;
                BitPosition = 24;
            }

            // C# shifts negative integers toward minus infinity; Rust's integer division used by
            // the wire-format reference truncates toward zero. This matters immediately after a
            // Rice reader hands back a non-byte-aligned position.
            internal int CurrentOffset => Position - ((24 - BitPosition) / 8);
            internal int RiceOffset => Position - ((24 - BitPosition + 7) >> 3);
            internal int RiceBitOffset => (BitPosition - 24) & 7;

            internal void Refill()
            {
                Require(BitPosition <= 24, "The entropy bit reader is invalid.");
                while (BitPosition > 0)
                {
                    if (Position < _end)
                        Bits |= (uint)Source[Position] << BitPosition;
                    BitPosition -= 8;
                    Position++;
                }
            }

            internal bool ReadBit()
            {
                Refill();
                return ReadBitNoRefill();
            }

            internal bool ReadBitNoRefill()
            {
                bool result = (Bits & 0x80000000) != 0;
                Bits <<= 1;
                BitPosition++;
                return result;
            }

            internal int ReadBitsNoRefill(int count)
            {
                Require(count is >= 1 and <= 24, "The entropy bit count is invalid.");
                int result = (int)(Bits >> (32 - count));
                Bits <<= count;
                BitPosition += count;
                return result;
            }

            internal int ReadBitsNoRefillZero(int count)
            {
                if (count == 0) return 0;
                return ReadBitsNoRefill(count);
            }

            internal int LeadingZeros() => BitOperations.LeadingZeroCount(Bits);

            internal int ReadFluff(int number)
            {
                if (number == 256) return 0;
                int x = Math.Min(257 - number, number) * 2;
                int y = BitOperations.Log2((uint)(x - 1)) + 1;
                uint value = Bits >> (32 - y);
                uint threshold = (uint)(1 << y) - (uint)x;
                if ((value >> 1) >= threshold)
                {
                    Bits <<= y;
                    BitPosition += y;
                    return (int)(value - threshold);
                }
                Bits <<= y - 1;
                BitPosition += y - 1;
                return (int)(value >> 1);
            }

            internal void ResetFrom(ref BitReader2 reader)
            {
                Position = reader.Position;
                Bits = 0;
                BitPosition = 24;
                Refill();
                Bits <<= reader.BitOffset;
                BitPosition += reader.BitOffset;
            }

            internal int ReadDistance(int value)
            {
                int count;
                uint rotated;
                uint mask;
                int result;
                if (value < 0xF0)
                {
                    count = (value >> 4) + 4;
                    rotated = BitOperations.RotateLeft(Bits | 1, count);
                    BitPosition += count;
                    mask = ((uint)2 << count) - 1;
                    Bits = rotated & ~mask;
                    result = checked((int)((rotated & mask) << 4) + (value & 15) - 248);
                }
                else
                {
                    count = value - 0xF0 + 4;
                    rotated = BitOperations.RotateLeft(Bits | 1, count);
                    BitPosition += count;
                    mask = ((uint)2 << count) - 1;
                    Bits = rotated & ~mask;
                    result = checked(8322816 + (int)((rotated & mask) << 12));
                    Refill();
                    result += (int)(Bits >> 20);
                    BitPosition += 12;
                    Bits <<= 12;
                }
                Refill();
                return result;
            }

            internal int ReadMore(int count)
            {
                int result;
                if (count <= 24)
                    result = ReadBitsNoRefillZero(count);
                else
                {
                    result = ReadBitsNoRefill(24) << (count - 24);
                    Refill();
                    result |= ReadBitsNoRefill(count - 24);
                }
                Refill();
                return result;
            }

            internal int ReadLength()
            {
                int count = LeadingZeros();
                Require(count <= 12, "The Kraken length code is invalid.");
                BitPosition += count;
                Bits <<= count;
                Refill();
                count += 7;
                BitPosition += count;
                int result = (int)(Bits >> (32 - count)) - 64;
                Bits <<= count;
                Refill();
                return result;
            }

            internal void RewindToUnread() => Position -= (24 - BitPosition) >> 3;
        }

        private ref struct BackwardBitReader
        {
            private readonly ReadOnlySpan<byte> _source;
            private readonly int _begin;
            internal int Position;
            internal uint Bits;
            internal int BitPosition;

            internal BackwardBitReader(ReadOnlySpan<byte> source, int position, int begin)
            {
                _source = source;
                Position = position;
                _begin = begin;
                Bits = 0;
                BitPosition = 24;
            }

            internal void Refill()
            {
                Require(BitPosition <= 24, "The reverse entropy bit reader is invalid.");
                while (BitPosition > 0)
                {
                    Position--;
                    if (Position >= _begin)
                        Bits |= (uint)_source[Position] << BitPosition;
                    BitPosition -= 8;
                }
            }

            internal int LeadingZeros() => BitOperations.LeadingZeroCount(Bits);

            internal int ReadDistance(int value)
            {
                int count;
                uint rotated;
                uint mask;
                int result;
                if (value < 0xF0)
                {
                    count = (value >> 4) + 4;
                    rotated = BitOperations.RotateLeft(Bits | 1, count);
                    BitPosition += count;
                    mask = ((uint)2 << count) - 1;
                    Bits = rotated & ~mask;
                    result = checked((int)((rotated & mask) << 4) + (value & 15) - 248);
                }
                else
                {
                    count = value - 0xF0 + 4;
                    rotated = BitOperations.RotateLeft(Bits | 1, count);
                    BitPosition += count;
                    mask = ((uint)2 << count) - 1;
                    Bits = rotated & ~mask;
                    result = checked(8322816 + (int)((rotated & mask) << 12));
                    Refill();
                    result += (int)(Bits >> 20);
                    BitPosition += 12;
                    Bits <<= 12;
                }
                Refill();
                return result;
            }

            internal int ReadMore(int count)
            {
                int result;
                if (count <= 24)
                {
                    result = count == 0 ? 0 : (int)(Bits >> (32 - count));
                    Bits <<= count;
                    BitPosition += count;
                }
                else
                {
                    result = (int)(Bits >> 8) << (count - 24);
                    Bits <<= 24;
                    BitPosition += 24;
                    Refill();
                    result |= (int)(Bits >> (32 - (count - 24)));
                    Bits <<= count - 24;
                    BitPosition += count - 24;
                }
                Refill();
                return result;
            }

            internal int ReadLength()
            {
                int count = LeadingZeros();
                Require(count <= 12, "The reverse Kraken length code is invalid.");
                BitPosition += count;
                Bits <<= count;
                Refill();
                count += 7;
                BitPosition += count;
                int result = (int)(Bits >> (32 - count)) - 64;
                Bits <<= count;
                Refill();
                return result;
            }

            internal void RewindToUnread() => Position += (24 - BitPosition) >> 3;
        }

        private ref struct BitReader2
        {
            private readonly ReadOnlySpan<byte> _source;
            private readonly int _end;
            internal int Position;
            internal int BitOffset;

            internal BitReader2(ReadOnlySpan<byte> source, int position, int bitOffset)
            {
                _source = source;
                _end = source.Length;
                Position = position;
                BitOffset = bitOffset;
            }

            internal bool ReadBit()
            {
                Require(Position < _end, "The Rice bit stream is truncated.");
                bool result = (_source[Position] & (0x80 >> BitOffset)) != 0;
                if (++BitOffset == 8)
                {
                    BitOffset = 0;
                    Position++;
                }
                return result;
            }

            internal int ReadBits(int count)
            {
                int result = 0;
                for (int i = 0; i < count; i++)
                    result = (result << 1) | (ReadBit() ? 1 : 0);
                return result;
            }
        }

        private static void DecodeRiceLengths(ref BitReader2 reader, Span<byte> destination)
        {
            for (int i = 0; i < destination.Length; i++)
            {
                int value = 0;
                while (!reader.ReadBit())
                {
                    Require(value < 255, "The Rice unary value is too large.");
                    value++;
                }
                destination[i] = (byte)value;
            }
        }

        private static void DecodeRiceBits(ref BitReader2 reader, Span<byte> destination, int bitCount)
        {
            if (bitCount == 0) return;
            Require(bitCount <= 3, "The Rice suffix width is invalid.");
            for (int i = 0; i < destination.Length; i++)
                destination[i] = checked((byte)((destination[i] << bitCount) | reader.ReadBits(bitCount)));
        }

        private static HuffRange[] ConvertToRanges(int symbolCount, int fluff, ReadOnlySpan<byte> values, ref BitReader bits)
        {
            int symbol = 0;
            int valueIndex = symbolCount;
            if ((fluff & 1) != 0)
            {
                bits.Refill();
                int width = values[valueIndex++];
                Require(width < 8, "The entropy range gap width is invalid.");
                symbol = bits.ReadBitsNoRefill(width + 1) + (1 << (width + 1)) - 1;
            }
            var ranges = new List<HuffRange>((fluff >> 1) + 1);
            int used = 0;
            for (int i = 0; i < (fluff >> 1); i++)
            {
                bits.Refill();
                int countWidth = values[valueIndex++];
                Require(countWidth < 9, "The entropy range length width is invalid.");
                int count = bits.ReadBitsNoRefillZero(countWidth) + (1 << countWidth);
                int gapWidth = values[valueIndex++];
                Require(gapWidth < 8, "The entropy range gap width is invalid.");
                int gap = bits.ReadBitsNoRefill(gapWidth + 1) + (1 << (gapWidth + 1)) - 1;
                ranges.Add(new HuffRange(symbol, count));
                used += count;
                symbol += count + gap;
            }
            Require(symbol < 256 && used < symbolCount && symbol + symbolCount - used <= 256,
                "The entropy ranges are invalid.");
            ranges.Add(new HuffRange(symbol, symbolCount - used));
            return ranges.ToArray();
        }

        private static uint ReadLe32(ReadOnlySpan<byte> value, int offset) =>
            (uint)(value[offset] | (value[offset + 1] << 8) | (value[offset + 2] << 16) | (value[offset + 3] << 24));
    }
}
