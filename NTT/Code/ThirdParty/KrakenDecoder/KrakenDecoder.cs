// Copyright (c) 2026 Aliphaticus
// Licensed under the MIT License. See LICENSE in the project root.

namespace Aliphaticus.KrakenDecoder
{
    /// <summary>
    /// Decompresses a Kraken payload into its expected uncompressed size.
    /// </summary>
    /// <remarks>
    /// This contract deliberately accepts the payload after the DCX header.  DCX parsing and the
    /// <c>IOodleCompressor</c> adapter belong in SoulsFormats, keeping this package format-agnostic.
    /// </remarks>
    public interface IKrakenDecoder
    {
        /// <exception cref="ArgumentException">The supplied payload is malformed or does not decode to exactly <paramref name="uncompressedSize"/> bytes.</exception>
        byte[] Decompress(ReadOnlySpan<byte> source, long uncompressedSize);
    }

    /// <summary>
    /// Creates one independent decoder state for each Kraken quantum.
    /// </summary>
    public interface IKrakenBlockDecoderFactory
    {
        /// <summary>Creates a decoder with fresh state for one Kraken quantum.</summary>
        IKrakenBlockDecoder Create();
    }

    /// <summary>
    /// Decodes exactly one Kraken quantum.
    /// </summary>
    public interface IKrakenBlockDecoder
    {
        /// <summary>Decodes one Kraken quantum.</summary>
        /// <param name="source">Compressed data beginning at the quantum header.</param>
        /// <param name="destination">The exact output span expected for the quantum.</param>
        /// <returns>The precise compressed bytes consumed and output bytes written.</returns>
        /// <remarks>
        /// A new decoder instance is requested for each quantum; Elden Ring's 0x40000-byte seek
        /// chunks must not share match-window state.
        /// </remarks>
        KrakenBlockDecodeResult Decode(ReadOnlySpan<byte> source, Span<byte> destination);
    }

    /// <summary>
    /// The bounded result of decoding one Kraken quantum.
    /// </summary>
    public readonly record struct KrakenBlockDecodeResult(int BytesConsumed, int BytesWritten);

    /// <summary>
    /// Applies the Elden Ring block lifecycle around a Kraken quantum decoder.
    /// </summary>
    public sealed class KrakenDecompressor(IKrakenBlockDecoderFactory blockDecoderFactory) : IKrakenDecoder
    {
        /// <summary>The seek-chunk length used by Elden Ring's Kraken streams.</summary>
        public const int BlockSize = 0x40000;

        private readonly IKrakenBlockDecoderFactory _blockDecoderFactory =
            blockDecoderFactory ?? throw new ArgumentNullException(nameof(blockDecoderFactory));

        /// <summary>Decompresses a complete Kraken payload to its declared output size.</summary>
        /// <param name="source">The bytes after the enclosing DCX header.</param>
        /// <param name="uncompressedSize">The expected uncompressed payload size.</param>
        /// <returns>The complete decoded payload.</returns>
        /// <exception cref="ArgumentException">The payload is malformed, truncated, or has trailing bytes.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="uncompressedSize"/> cannot be represented by a managed array.</exception>
        public byte[] Decompress(ReadOnlySpan<byte> source, long uncompressedSize)
        {
            if (uncompressedSize < 0 || uncompressedSize > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(uncompressedSize),
                    "The managed decoder supports output sizes from 0 through Int32.MaxValue.");

            if (uncompressedSize == 0)
            {
                if (!source.IsEmpty)
                    throw new ArgumentException("A zero-length output cannot have a compressed payload.", nameof(source));

                return [];
            }

            if (source.IsEmpty)
                throw new ArgumentException("The compressed payload is truncated.", nameof(source));

            byte[] output = new byte[(int)uncompressedSize];
            int sourceOffset = 0;
            int outputOffset = 0;

            while (outputOffset < output.Length)
            {
                int blockLength = Math.Min(BlockSize, output.Length - outputOffset);
                IKrakenBlockDecoder decoder = _blockDecoderFactory.Create()
                                              ?? throw new InvalidOperationException(
                                                  "The block decoder factory returned null.");

                KrakenBlockDecodeResult result = decoder.Decode(
                    source[sourceOffset..], output.AsSpan(outputOffset, blockLength));

                ValidateResult(result, source.Length - sourceOffset, blockLength);
                sourceOffset += result.BytesConsumed;
                outputOffset += result.BytesWritten;
            }

            if (sourceOffset != source.Length)
                throw new ArgumentException("The Kraken payload has trailing bytes.", nameof(source));

            return output;
        }

        private static void ValidateResult(KrakenBlockDecodeResult result, int availableSource, int requestedOutput)
        {
            if (result.BytesConsumed <= 0 || result.BytesConsumed > availableSource)
                throw new ArgumentException("The Kraken block decoder reported an invalid compressed-byte count.");

            if (result.BytesWritten != requestedOutput)
                throw new ArgumentException("The Kraken block decoder did not produce the expected quantum size.");
        }
    }
}
