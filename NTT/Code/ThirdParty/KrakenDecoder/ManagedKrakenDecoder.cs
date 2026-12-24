// Copyright (c) 2026 Aliphaticus
// Licensed under the MIT License. See LICENSE in the project root.

namespace Aliphaticus.KrakenDecoder;

/// <summary>
/// The managed entry point for decoding Kraken payloads.
/// </summary>
/// <remarks>
/// A decoder instance is reusable, while the block decoder it uses is deliberately not: a new
/// <see cref="KrakenBlockDecoder"/> is constructed for every 0x40000-byte Elden Ring seek chunk.
/// This preserves the reset match-window semantics required by those streams.
/// </remarks>
public sealed class ManagedKrakenDecoder : IKrakenDecoder
{
    private readonly KrakenDecompressor _decompressor;

    /// <summary>
    /// Creates the managed Kraken decoder using the built-in quantum decoder.
    /// </summary>
    public ManagedKrakenDecoder()
        : this(new ManagedKrakenBlockDecoderFactory())
    {
    }

    /// <summary>
    /// Creates a managed decoder with the supplied per-quantum decoder factory.
    /// </summary>
    /// <remarks>
    /// This overload primarily permits the entropy-core implementation and its tests to supply
    /// the codec behind the already validated Kraken framing.
    /// </remarks>
    public ManagedKrakenDecoder(IKrakenBlockDecoderFactory blockDecoderFactory)
    {
        _decompressor = new KrakenDecompressor(blockDecoderFactory);
    }

    /// <inheritdoc />
    public byte[] Decompress(ReadOnlySpan<byte> source, long uncompressedSize)
        => _decompressor.Decompress(source, uncompressedSize);

    private sealed class ManagedKrakenBlockDecoderFactory : IKrakenBlockDecoderFactory
    {
        public IKrakenBlockDecoder Create() => new KrakenBlockDecoder(new KrakenQuantumDecoder());
    }
}
