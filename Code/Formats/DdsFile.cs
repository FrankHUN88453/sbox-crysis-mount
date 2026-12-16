using System;
using System.IO;

namespace CrysisMount.Formats;

/// <summary>
/// Decodes one mip of a CryEngine DDS to RGBA8888. The game splits a texture over several files:
/// "x.dds.0" has the header and the smallest mips, "x.dds.1" upwards have one larger mip each,
/// the highest number being the full size image.
/// </summary>
public sealed class DdsFile
{
	public enum Layout { Unknown, Dxt1, Dxt3, Dxt5, Ati2, Rgba32, Rgb24, Gray8 }

	public int Width { get; private set; }
	public int Height { get; private set; }
	public int MipCount { get; private set; }
	public Layout Format { get; private set; }
	public bool IsCube { get; private set; }
	public bool HasAlpha { get; private set; }

	uint _rMask, _gMask, _bMask, _aMask;
	byte[] _header;

	public static DdsFile ReadHeader( byte[] header )
	{
		if ( header is null || header.Length < 128 || header[0] != 'D' || header[1] != 'D' || header[2] != 'S' ) return null;

		var dds = new DdsFile
		{
			_header = header,
			Height = BitConverter.ToInt32( header, 12 ),
			Width = BitConverter.ToInt32( header, 16 ),
			MipCount = Math.Max( 1, BitConverter.ToInt32( header, 28 ) ),
			IsCube = (BitConverter.ToUInt32( header, 112 ) & 0x200) != 0
		};

		uint flags = BitConverter.ToUInt32( header, 80 );
		uint fourCc = BitConverter.ToUInt32( header, 84 );
		uint bits = BitConverter.ToUInt32( header, 88 );
		dds._rMask = BitConverter.ToUInt32( header, 92 );
		dds._gMask = BitConverter.ToUInt32( header, 96 );
		dds._bMask = BitConverter.ToUInt32( header, 100 );
		dds._aMask = BitConverter.ToUInt32( header, 104 );

		if ( (flags & 4) != 0 )
		{
			dds.Format = fourCc switch
			{
				0x31545844 => Layout.Dxt1,
				0x33545844 => Layout.Dxt3,
				0x35545844 => Layout.Dxt5,
				0x32495441 => Layout.Ati2,
				_ => Layout.Unknown
			};
			dds.HasAlpha = dds.Format is Layout.Dxt3 or Layout.Dxt5;
		}
		else if ( bits == 32 )
		{
			dds.Format = Layout.Rgba32;
			dds.HasAlpha = (flags & 1) != 0 && dds._aMask != 0;
		}
		else if ( bits == 24 ) dds.Format = Layout.Rgb24;
		else if ( bits == 8 ) dds.Format = Layout.Gray8;

		if ( dds.Width <= 0 || dds.Height <= 0 || dds.Width > 16384 || dds.Height > 16384 ) return null;
		return dds;
	}

	public int MipWidth( int mip ) => Math.Max( 1, Width >> mip );
	public int MipHeight( int mip ) => Math.Max( 1, Height >> mip );

	public int MipSize( int mip )
	{
		int w = MipWidth( mip ), h = MipHeight( mip );
		int blocks = Math.Max( 1, (w + 3) / 4 ) * Math.Max( 1, (h + 3) / 4 );
		return Format switch
		{
			Layout.Dxt1 => blocks * 8,
			Layout.Dxt3 or Layout.Dxt5 or Layout.Ati2 => blocks * 16,
			Layout.Rgba32 => w * h * 4,
			Layout.Rgb24 => w * h * 3,
			Layout.Gray8 => w * h,
			_ => 0
		};
	}

	/// <summary>
	/// The first mip that is no larger than <paramref name="maxSize"/> on its longest side.
	/// </summary>
	public int PickMip( int maxSize )
	{
		int mip = 0;
		while ( mip < MipCount - 1 && Math.Max( MipWidth( mip ), MipHeight( mip ) ) > maxSize ) mip++;
		return mip;
	}

	/// <summary>
	/// Find a mip's bytes. <paramref name="splitCount"/> is the highest ".N" file there is (0 when the
	/// texture isn't split), and <paramref name="readSplit"/> reads one of those files.
	/// </summary>
	public byte[] ReadMip( int mip, int splitCount, Func<int, byte[]> readSplit, out int offset )
	{
		offset = 0;
		int size = MipSize( mip );
		if ( size <= 0 ) return null;

		// Mip 0 is in file N, mip 1 in file N-1 and so on; whatever is left sits after the header.
		if ( mip < splitCount )
		{
			var file = readSplit( splitCount - mip );
			return file is not null && file.Length >= size ? file : null;
		}

		offset = 128;
		for ( int i = splitCount; i < mip; i++ ) offset += MipSize( i );
		return offset + size <= _header.Length ? _header : null;
	}

	/// <summary>
	/// Decode to RGBA8888, top row first.
	/// </summary>
	public byte[] Decode( byte[] data, int offset, int mip, bool normalMap )
	{
		int w = MipWidth( mip ), h = MipHeight( mip );
		var rgba = new byte[w * h * 4];

		switch ( Format )
		{
			case Layout.Dxt1:
			case Layout.Dxt3:
			case Layout.Dxt5:
			case Layout.Ati2:
				DecodeBlocks( data, offset, w, h, rgba );
				break;
			case Layout.Rgba32:
				DecodeMasked( data, offset, w, h, rgba );
				break;
			case Layout.Rgb24:
				for ( int i = 0; i < w * h; i++ )
				{
					rgba[i * 4] = data[offset + i * 3 + 2];
					rgba[i * 4 + 1] = data[offset + i * 3 + 1];
					rgba[i * 4 + 2] = data[offset + i * 3];
					rgba[i * 4 + 3] = 255;
				}
				break;
			case Layout.Gray8:
				for ( int i = 0; i < w * h; i++ )
				{
					byte v = data[offset + i];
					rgba[i * 4] = rgba[i * 4 + 1] = rgba[i * 4 + 2] = v;
					rgba[i * 4 + 3] = 255;
				}
				break;
			default:
				return null;
		}

		if ( normalMap ) RebuildNormals( rgba );
		return rgba;
	}

	static int Shift( uint mask )
	{
		if ( mask == 0 ) return 0;
		int shift = 0;
		while ( (mask & 1) == 0 ) { mask >>= 1; shift++; }
		return shift;
	}

	void DecodeMasked( byte[] data, int offset, int w, int h, byte[] rgba )
	{
		int rs = Shift( _rMask ), gs = Shift( _gMask ), bs = Shift( _bMask ), als = Shift( _aMask );
		for ( int i = 0; i < w * h; i++ )
		{
			uint px = BitConverter.ToUInt32( data, offset + i * 4 );
			rgba[i * 4] = (byte)((px & _rMask) >> rs);
			rgba[i * 4 + 1] = (byte)((px & _gMask) >> gs);
			rgba[i * 4 + 2] = (byte)((px & _bMask) >> bs);
			rgba[i * 4 + 3] = HasAlpha ? (byte)((px & _aMask) >> als) : (byte)255;
		}
	}

	void DecodeBlocks( byte[] data, int offset, int w, int h, byte[] rgba )
	{
		Span<byte> block = stackalloc byte[64];
		Span<byte> alpha = stackalloc byte[16];
		int bw = Math.Max( 1, (w + 3) / 4 ), bh = Math.Max( 1, (h + 3) / 4 );
		int blockSize = Format == Layout.Dxt1 ? 8 : 16;
		if ( offset + bw * bh * blockSize > data.Length ) throw new InvalidDataException( "DDS mip is truncated" );

		for ( int by = 0; by < bh; by++ )
		{
			for ( int bx = 0; bx < bw; bx++ )
			{
				int p = offset + (by * bw + bx) * blockSize;

				if ( Format == Layout.Ati2 )
				{
					// Two interpolated channels: X then Y. Z is rebuilt afterwards.
					Span<byte> second = stackalloc byte[16];
					InterpolatedAlpha( data, p, alpha );
					InterpolatedAlpha( data, p + 8, second );
					for ( int i = 0; i < 16; i++ )
					{
						block[i * 4] = second[i];
						block[i * 4 + 1] = alpha[i];
						block[i * 4 + 2] = 255;
						block[i * 4 + 3] = 255;
					}
				}
				else if ( Format == Layout.Dxt1 )
				{
					Color( data, p, block, true );
				}
				else
				{
					Color( data, p + 8, block, false );
					if ( Format == Layout.Dxt3 )
					{
						for ( int i = 0; i < 16; i++ )
						{
							int nibble = (data[p + i / 2] >> ((i & 1) * 4)) & 0xF;
							block[i * 4 + 3] = (byte)(nibble * 17);
						}
					}
					else
					{
						InterpolatedAlpha( data, p, alpha );
						for ( int i = 0; i < 16; i++ ) block[i * 4 + 3] = alpha[i];
					}
				}

				for ( int y = 0; y < 4; y++ )
				{
					int py = by * 4 + y;
					if ( py >= h ) break;
					for ( int x = 0; x < 4; x++ )
					{
						int px = bx * 4 + x;
						if ( px >= w ) break;
						int d = (py * w + px) * 4, s = (y * 4 + x) * 4;
						rgba[d] = block[s];
						rgba[d + 1] = block[s + 1];
						rgba[d + 2] = block[s + 2];
						rgba[d + 3] = block[s + 3];
					}
				}
			}
		}
	}

	static void Color( byte[] data, int p, Span<byte> block, bool punchThrough )
	{
		int c0 = data[p] | (data[p + 1] << 8);
		int c1 = data[p + 2] | (data[p + 3] << 8);
		uint bits = BitConverter.ToUInt32( data, p + 4 );

		Span<byte> palette = stackalloc byte[16];
		Expand( c0, palette, 0 );
		Expand( c1, palette, 4 );

		if ( c0 > c1 || !punchThrough )
		{
			for ( int i = 0; i < 3; i++ )
			{
				palette[8 + i] = (byte)((2 * palette[i] + palette[4 + i] + 1) / 3);
				palette[12 + i] = (byte)((palette[i] + 2 * palette[4 + i] + 1) / 3);
			}
			palette[11] = 255;
			palette[15] = 255;
		}
		else
		{
			for ( int i = 0; i < 3; i++ ) palette[8 + i] = (byte)((palette[i] + palette[4 + i]) / 2);
			palette[11] = 255;
			palette[12] = palette[13] = palette[14] = palette[15] = 0;
		}

		for ( int i = 0; i < 16; i++ )
		{
			int index = (int)((bits >> (i * 2)) & 3) * 4;
			block[i * 4] = palette[index];
			block[i * 4 + 1] = palette[index + 1];
			block[i * 4 + 2] = palette[index + 2];
			block[i * 4 + 3] = palette[index + 3];
		}
	}

	static void Expand( int c, Span<byte> palette, int at )
	{
		int r = (c >> 11) & 31, g = (c >> 5) & 63, b = c & 31;
		palette[at] = (byte)((r << 3) | (r >> 2));
		palette[at + 1] = (byte)((g << 2) | (g >> 4));
		palette[at + 2] = (byte)((b << 3) | (b >> 2));
		palette[at + 3] = 255;
	}

	static void InterpolatedAlpha( byte[] data, int p, Span<byte> output )
	{
		int a0 = data[p], a1 = data[p + 1];
		Span<byte> table = stackalloc byte[8];
		table[0] = (byte)a0;
		table[1] = (byte)a1;
		if ( a0 > a1 )
		{
			for ( int i = 1; i < 7; i++ ) table[i + 1] = (byte)(((7 - i) * a0 + i * a1 + 3) / 7);
		}
		else
		{
			for ( int i = 1; i < 5; i++ ) table[i + 1] = (byte)(((5 - i) * a0 + i * a1 + 2) / 5);
			table[6] = 0;
			table[7] = 255;
		}

		ulong bits = 0;
		for ( int i = 0; i < 6; i++ ) bits |= (ulong)data[p + 2 + i] << (8 * i);
		for ( int i = 0; i < 16; i++ ) output[i] = table[(int)((bits >> (i * 3)) & 7)];
	}

	/// <summary>
	/// CryEngine keeps normal maps as two channels, either in ATI2 or as DXT5 with X in alpha.
	/// Turn either into a regular RGB tangent space normal.
	/// </summary>
	void RebuildNormals( byte[] rgba )
	{
		bool swizzled = Format == Layout.Dxt5;
		for ( int i = 0; i < rgba.Length; i += 4 )
		{
			float x = ((swizzled ? rgba[i + 3] : rgba[i]) / 255f) * 2f - 1f;
			float y = (rgba[i + 1] / 255f) * 2f - 1f;
			float z = MathF.Sqrt( Math.Max( 0f, 1f - x * x - y * y ) );
			rgba[i] = (byte)Math.Clamp( (x * 0.5f + 0.5f) * 255f, 0f, 255f );
			rgba[i + 1] = (byte)Math.Clamp( (y * 0.5f + 0.5f) * 255f, 0f, 255f );
			rgba[i + 2] = (byte)Math.Clamp( (z * 0.5f + 0.5f) * 255f, 0f, 255f );
			rgba[i + 3] = 255;
		}
	}
}
