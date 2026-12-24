// Copyright (c) 2026 Aliphaticus
// Licensed under the MIT License. See LICENSE in the project root.

namespace Aliphaticus.KrakenDecoder
{
    /// <summary>
    /// Decompresses the entropy-coded part of a single Kraken quantum.
    /// </summary>
    /// <remarks>
    /// An instance belongs to one <see cref="KrakenBlockDecoder"/> and therefore one ER seek
    /// chunk. The outer <see cref="KrakenDecompressor"/> creates a new block decoder every 0x40000
    /// output bytes, so its match history cannot cross an ER reset boundary.
    /// </remarks>
    public interface IKrakenCompressedQuantumDecoder
    {
        /// <summary>Decompresses an entropy-coded Kraken quantum into its exact output span.</summary>
        /// <param name="source">The compressed quantum bytes.</param>
        /// <param name="destination">The exact destination span for decoded bytes.</param>
        void Decompress(ReadOnlySpan<byte> source, Span<byte> destination);
    }

    /// <summary>
    /// Parses and decodes one Elden Ring Kraken block.
    /// </summary>
    /// <remarks>
    /// This is a scoped C# port of oozextract's block/quantum framing. It accepts only decoder type
    /// 6 (Kraken); all other Oodle formats are rejected before any codec work begins.
    /// </remarks>
    public sealed class KrakenBlockDecoder(IKrakenCompressedQuantumDecoder compressedQuantumDecoder) : IKrakenBlockDecoder
    {
        private const byte KrakenDecoderType = 0x06;
        private const int BlockHeaderLength = 2;
        private const int QuantumHeaderLength = 3;
        private const int QuantumSizeMask = 0x3FFFF;

        private readonly IKrakenCompressedQuantumDecoder _compressedQuantumDecoder =
            compressedQuantumDecoder ?? throw new ArgumentNullException(nameof(compressedQuantumDecoder));

        /// <inheritdoc />
        public KrakenBlockDecodeResult Decode(ReadOnlySpan<byte> source, Span<byte> destination)
        {
            if (destination.IsEmpty || destination.Length > KrakenDecompressor.BlockSize)
                throw new ArgumentException("A Kraken block destination must contain from 1 through 0x40000 bytes.",
                    nameof(destination));

            if (source.Length < BlockHeaderLength)
                throw new ArgumentException("The Kraken block header is truncated.", nameof(source));

            byte flags = source[0];
            byte decoderType = source[1];
            ValidateBlockHeader(flags, decoderType);

            int inputOffset = BlockHeaderLength;
            bool uncompressed = (flags & 0x40) != 0;
            if (uncompressed)
            {
                RequireAvailable(source, inputOffset, destination.Length);
                source.Slice(inputOffset, destination.Length).CopyTo(destination);
                return new KrakenBlockDecodeResult(inputOffset + destination.Length, destination.Length);
            }

            if (source.Length < inputOffset + QuantumHeaderLength)
                throw new ArgumentException("The Kraken quantum header is truncated.", nameof(source));

            int quantumHeader = (source[inputOffset] << 16) | (source[inputOffset + 1] << 8) | source[inputOffset + 2];
            inputOffset += QuantumHeaderLength;
            int compressedSize = quantumHeader & QuantumSizeMask;

            if (compressedSize != QuantumSizeMask)
            {
                compressedSize++;
                RequireAvailable(source, inputOffset, compressedSize);
                _compressedQuantumDecoder.Decompress(source.Slice(inputOffset, compressedSize), destination);
                return new KrakenBlockDecodeResult(inputOffset + compressedSize, destination.Length);
            }

            // Large Kraken blocks have no whole-match form. The only supported special quantum is
            // memset: upper flag value one followed by the fill byte.
            if ((quantumHeader >> 18) != 1)
                throw new ArgumentException("The Kraken quantum header specifies an unsupported special block.",
                    nameof(source));

            RequireAvailable(source, inputOffset, 1);
            destination.Fill(source[inputOffset]);
            return new KrakenBlockDecodeResult(inputOffset + 1, destination.Length);
        }

        private static void ValidateBlockHeader(byte flags, byte decoderType)
        {
            if ((flags & 0x0F) != 0x0C || ((flags >> 4) & 0x03) != 0)
                throw new ArgumentException("The block does not have a valid Oodle quantum header.");

            if ((decoderType & 0x7F) != KrakenDecoderType)
                throw new ArgumentException("Only Kraken decoder type 6 is supported.");
        }

        private static void RequireAvailable(ReadOnlySpan<byte> source, int offset, int length)
        {
            if (length < 0 || offset > source.Length - length)
                throw new ArgumentException("The Kraken payload is truncated.", nameof(source));
        }
    }
}
