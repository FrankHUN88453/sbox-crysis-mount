using System;
using System.IO;

namespace CrysisMount.Formats;

/// <summary>
/// A small raw DEFLATE (RFC 1951) decoder, so pak entries can be read without any platform compression library.
/// </summary>
public sealed class Inflate
{
	const int MaxBits = 15;

	static readonly ushort[] LengthBase = { 3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258 };
	static readonly ushort[] LengthExtra = { 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0 };
	static readonly ushort[] DistBase = { 1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577 };
	static readonly ushort[] DistExtra = { 0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13 };
	static readonly byte[] CodeLengthOrder = { 16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15 };

	sealed class Huffman
	{
		public readonly ushort[] Count = new ushort[MaxBits + 1];
		public readonly ushort[] Symbol;

		public Huffman( int symbols ) => Symbol = new ushort[symbols];

		public void Build( byte[] lengths, int offset, int n )
		{
			Array.Clear( Count );
			for ( int i = 0; i < n; i++ ) Count[lengths[offset + i]]++;
			Count[0] = 0;

			Span<ushort> offs = stackalloc ushort[MaxBits + 1];
			for ( int len = 1; len < MaxBits; len++ ) offs[len + 1] = (ushort)(offs[len] + Count[len]);

			for ( int i = 0; i < n; i++ )
			{
				int len = lengths[offset + i];
				if ( len != 0 ) Symbol[offs[len]++] = (ushort)i;
			}
		}
	}

	static Huffman _fixedLit;
	static Huffman _fixedDist;
	static readonly object _fixedLock = new();

	readonly byte[] _in;
	int _inPos;
	readonly int _inEnd;
	uint _bitBuf;
	int _bitCount;

	readonly byte[] _out;
	int _outPos;

	Inflate( byte[] input, int offset, int length, int outputSize )
	{
		_in = input;
		_inPos = offset;
		_inEnd = offset + length;
		_out = new byte[outputSize];
	}

	public static byte[] Decompress( byte[] input, int offset, int length, int outputSize )
	{
		var state = new Inflate( input, offset, length, outputSize );
		state.Run();
		return state._out;
	}

	/// <summary>
	/// Inflate one stream and say how many bytes of the input it took, for streams laid end to end
	/// whose stored sizes cannot be trusted to find the next.
	/// </summary>
	public static byte[] Decompress( byte[] input, int offset, int length, int outputSize, out int consumed )
	{
		var state = new Inflate( input, offset, length, outputSize );
		state.Run();
		// Whole bytes still waiting in the bit buffer were read ahead and belong to whatever follows.
		consumed = state._inPos - state._bitCount / 8 - offset;
		return state._out;
	}

	/// <summary>For data whose stated size can't be trusted: inflate up to a limit and return what came out.</summary>
	public static byte[] DecompressUpTo( byte[] input, int offset, int length, int limit )
	{
		var state = new Inflate( input, offset, length, limit );
		state.Run();
		var result = new byte[state._outPos];
		Buffer.BlockCopy( state._out, 0, result, 0, result.Length );
		return result;
	}

	int Bits( int need )
	{
		while ( _bitCount < need )
		{
			if ( _inPos >= _inEnd ) throw new InvalidDataException( "Deflate stream ended early" );
			_bitBuf |= (uint)_in[_inPos++] << _bitCount;
			_bitCount += 8;
		}

		int value = (int)(_bitBuf & ((1u << need) - 1));
		_bitBuf >>= need;
		_bitCount -= need;
		return value;
	}

	int Decode( Huffman h )
	{
		int code = 0, first = 0, index = 0;
		for ( int len = 1; len <= MaxBits; len++ )
		{
			code |= Bits( 1 );
			int count = h.Count[len];
			if ( code - count < first ) return h.Symbol[index + (code - first)];
			index += count;
			first += count;
			first <<= 1;
			code <<= 1;
		}

		throw new InvalidDataException( "Bad deflate code" );
	}

	void Run()
	{
		bool last;
		do
		{
			last = Bits( 1 ) == 1;
			int type = Bits( 2 );
			switch ( type )
			{
				case 0: Stored(); break;
				case 1: FixedBlock(); break;
				case 2: DynamicBlock(); break;
				default: throw new InvalidDataException( "Bad deflate block type" );
			}
		} while ( !last && _outPos < _out.Length );
	}

	void Stored()
	{
		_bitBuf = 0;
		_bitCount = 0;
		if ( _inPos + 4 > _inEnd ) throw new InvalidDataException( "Deflate stream ended early" );
		int len = _in[_inPos] | (_in[_inPos + 1] << 8);
		_inPos += 4;
		if ( _inPos + len > _inEnd || _outPos + len > _out.Length ) throw new InvalidDataException( "Bad stored block" );
		Buffer.BlockCopy( _in, _inPos, _out, _outPos, len );
		_inPos += len;
		_outPos += len;
	}

	void FixedBlock()
	{
		lock ( _fixedLock )
		{
			if ( _fixedLit is null )
			{
				var lengths = new byte[288];
				int i = 0;
				for ( ; i < 144; i++ ) lengths[i] = 8;
				for ( ; i < 256; i++ ) lengths[i] = 9;
				for ( ; i < 280; i++ ) lengths[i] = 7;
				for ( ; i < 288; i++ ) lengths[i] = 8;
				var lit = new Huffman( 288 );
				lit.Build( lengths, 0, 288 );

				var dl = new byte[30];
				for ( i = 0; i < 30; i++ ) dl[i] = 5;
				var dist = new Huffman( 30 );
				dist.Build( dl, 0, 30 );

				_fixedDist = dist;
				_fixedLit = lit;
			}
		}

		Codes( _fixedLit, _fixedDist );
	}

	void DynamicBlock()
	{
		int nlen = Bits( 5 ) + 257;
		int ndist = Bits( 5 ) + 1;
		int ncode = Bits( 4 ) + 4;
		if ( nlen > 286 || ndist > 30 ) throw new InvalidDataException( "Bad deflate counts" );

		var lengths = new byte[320];
		for ( int i = 0; i < ncode; i++ ) lengths[CodeLengthOrder[i]] = (byte)Bits( 3 );

		var lencode = new Huffman( 19 );
		lencode.Build( lengths, 0, 19 );

		int index = 0;
		Array.Clear( lengths );
		var tmp = new byte[320];
		while ( index < nlen + ndist )
		{
			int symbol = Decode( lencode );
			if ( symbol < 16 )
			{
				tmp[index++] = (byte)symbol;
				continue;
			}

			int len = 0, repeat;
			if ( symbol == 16 )
			{
				if ( index == 0 ) throw new InvalidDataException( "Bad deflate repeat" );
				len = tmp[index - 1];
				repeat = 3 + Bits( 2 );
			}
			else if ( symbol == 17 ) repeat = 3 + Bits( 3 );
			else repeat = 11 + Bits( 7 );

			if ( index + repeat > nlen + ndist ) throw new InvalidDataException( "Bad deflate repeat" );
			while ( repeat-- > 0 ) tmp[index++] = (byte)len;
		}

		var lit = new Huffman( 288 );
		lit.Build( tmp, 0, nlen );
		var dist = new Huffman( 30 );
		dist.Build( tmp, nlen, ndist );
		Codes( lit, dist );
	}

	void Codes( Huffman lit, Huffman dist )
	{
		while ( true )
		{
			int symbol = Decode( lit );
			if ( symbol < 256 )
			{
				if ( _outPos >= _out.Length ) throw new InvalidDataException( "Deflate output overflow" );
				_out[_outPos++] = (byte)symbol;
				continue;
			}

			if ( symbol == 256 ) return;

			symbol -= 257;
			if ( symbol >= 29 ) throw new InvalidDataException( "Bad deflate length" );
			int len = LengthBase[symbol] + Bits( LengthExtra[symbol] );

			int ds = Decode( dist );
			if ( ds >= 30 ) throw new InvalidDataException( "Bad deflate distance" );
			int d = DistBase[ds] + Bits( DistExtra[ds] );
			if ( d > _outPos || _outPos + len > _out.Length ) throw new InvalidDataException( "Bad deflate reference" );

			int from = _outPos - d;
			for ( int i = 0; i < len; i++ ) _out[_outPos++] = _out[from++];
		}
	}
}
