using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace CrysisMount.Formats;

/// <summary>
/// Reader for the vector movies (.gfx, a Flash movie container) the game keeps its screens in.
/// Reads shapes, text fields, clips and their timelines; scripts inside the movie are not run.
/// </summary>
public sealed class GfxFile
{
	/// <summary>x' = A·x + C·y + Tx, y' = B·x + D·y + Ty</summary>
	public struct Affine
	{
		public float A, B, C, D, Tx, Ty;

		public static Affine Identity => new() { A = 1f, D = 1f };

		/// <summary>The transform that applies this one first and then <paramref name="parent"/>.</summary>
		public Affine Then( Affine parent ) => new()
		{
			A = parent.A * A + parent.C * B,
			B = parent.B * A + parent.D * B,
			C = parent.A * C + parent.C * D,
			D = parent.B * C + parent.D * D,
			Tx = parent.A * Tx + parent.C * Ty + parent.Tx,
			Ty = parent.B * Tx + parent.D * Ty + parent.Ty,
		};

		public bool Invert( out Affine inverse )
		{
			float det = A * D - B * C;
			inverse = Identity;
			if ( MathF.Abs( det ) < 1e-12f ) return false;
			float i = 1f / det;
			inverse = new Affine { A = D * i, B = -B * i, C = -C * i, D = A * i };
			inverse.Tx = -(inverse.A * Tx + inverse.C * Ty);
			inverse.Ty = -(inverse.B * Tx + inverse.D * Ty);
			return true;
		}
	}

	public struct Rgba
	{
		public float R, G, B, A;
		public static Rgba White => new() { R = 1f, G = 1f, B = 1f, A = 1f };
	}

	public enum FillKind { Solid, Linear, Radial, Bitmap }

	public sealed class FillStyle
	{
		public FillKind Kind;
		public Rgba Color;
		public Affine Matrix;
		public float[] Stops;
		public Rgba[] StopColors;
		public int Bitmap;
	}

	public sealed class LineStyle
	{
		public float Width;
		public Rgba Color;
	}

	public struct Edge
	{
		public float X0, Y0, Cx, Cy, X1, Y1;
		public bool Curve;
	}

	public sealed class Shape
	{
		public int Id;
		public float MinX, MinY, MaxX, MaxY;
		public List<FillStyle> Fills = new();
		public List<LineStyle> Lines = new();
		/// <summary>Edges around each fill, turned so the fill lies on one side.</summary>
		public List<List<Edge>> FillEdges = new();
		public List<List<Edge>> LineEdges = new();
	}

	public sealed class TextField
	{
		public int Id;
		public float MinX, MinY, MaxX, MaxY;
		public float Height;
		public Rgba Color = Rgba.White;
		public int Align;
		public string Variable, Text;
	}

	public sealed class Placement
	{
		public bool Remove, Move;
		public int Depth, Character = -1, ClipDepth, Ratio = -1;
		public Affine? Matrix;
		public Rgba? Multiply;
		public string Name;
	}

	public sealed class Clip
	{
		public int Id;
		public List<List<Placement>> Frames = new();
		public Dictionary<string, int> Labels = new( StringComparer.OrdinalIgnoreCase );
		public HashSet<int> Stops = new();
	}

	public sealed class Image
	{
		public int Id, Width, Height;
		public string File;
		public byte[] Rgba;
	}

	public float Width, Height, FrameRate;
	public Clip Root = new();
	public Dictionary<int, Shape> Shapes = new();
	public Dictionary<int, TextField> Texts = new();
	public Dictionary<int, Clip> Clips = new();
	public Dictionary<int, Image> Images = new();
	public Dictionary<string, int> Exports = new( StringComparer.OrdinalIgnoreCase );

	byte[] _data;
	int _pos, _bitPos;

	public static GfxFile Read( byte[] file )
	{
		if ( file == null || file.Length < 12 ) return null;

		string signature = Encoding.ASCII.GetString( file, 0, 3 );
		byte[] body;

		if ( signature is "CFX" or "CWS" )
		{
			// Two bytes of zlib header precede the deflate data. The size in the header is not always right.
			body = Inflate.DecompressUpTo( file, 10, file.Length - 10, 16 * 1024 * 1024 );
		}
		else if ( signature is "GFX" or "FWS" )
		{
			body = new byte[file.Length - 8];
			Array.Copy( file, 8, body, 0, body.Length );
		}
		else return null;

		var movie = new GfxFile { _data = body };
		movie.ReadMovie();
		movie._data = null;
		return movie;
	}

	void ReadMovie()
	{
		ReadRect( out float x0, out float y0, out float x1, out float y1 );
		Width = x1 - x0;
		Height = y1 - y0;
		FrameRate = _data[_pos + 1] + _data[_pos] / 256f;
		_pos += 4;
		ReadTags( Root, _data.Length );
	}

	void ReadTags( Clip clip, int end )
	{
		var frame = new List<Placement>();

		while ( _pos + 2 <= end )
		{
			int head = U16();
			int code = head >> 6, length = head & 63;
			if ( length == 63 ) length = (int)U32();
			int next = _pos + length;
			if ( next > _data.Length ) break;

			try
			{
				switch ( code )
				{
					case 0:
						if ( frame.Count > 0 ) clip.Frames.Add( frame );
						_pos = next;
						return;
					case 1:
						clip.Frames.Add( frame );
						frame = new List<Placement>();
						break;
					case 2: case 22: case 32: case 83:
						ReadShape( code == 2 ? 1 : code == 22 ? 2 : code == 32 ? 3 : 4 );
						break;
					case 12:
						if ( HasStop( _pos, next ) ) clip.Stops.Add( clip.Frames.Count );
						break;
					case 26: case 70:
						frame.Add( ReadPlace( code == 70, next ) );
						break;
					case 5: case 28:
						if ( code == 5 ) U16();
						frame.Add( new Placement { Remove = true, Depth = U16() } );
						break;
					case 37:
						ReadText();
						break;
					case 39:
					{
						var child = new Clip { Id = U16() };
						U16();
						ReadTags( child, next );
						Clips[child.Id] = child;
						break;
					}
					case 43:
						clip.Labels[String()] = clip.Frames.Count;
						break;
					case 56:
					{
						int count = U16();
						for ( int i = 0; i < count; i++ ) { int id = U16(); Exports[String()] = id; }
						break;
					}
					case 20: case 36:
					{
						var image = new Image { Id = U16() };
						int fmt = _data[_pos++];
						image.Width = U16();
						image.Height = U16();
						bool alpha = code == 36;
						if ( image.Width > 0 && image.Height > 0 && image.Width <= 4096 && image.Height <= 4096 )
						{
							int paletteCount = fmt == 3 ? _data[_pos++] + 1 : 0;
							int compLen = next - _pos;
							if ( compLen > 0 )
							{
								try
								{
									var raw = Inflate.DecompressUpTo( _data, _pos + 2, compLen - 2, image.Width * image.Height * 4 + paletteCount * (alpha ? 4 : 3) + 4096 );
									image.Rgba = DecodeLossless( raw, image.Width, image.Height, fmt, paletteCount, alpha );
								}
								catch { }
							}
						}
						if ( image.Rgba is not null ) Images[image.Id] = image;
						break;
					}
					case 1009:
					{
						var image = new Image { Id = U16() };
						U16();
						image.Width = U16();
						image.Height = U16();
						int nameLength = _data[_pos++];
						_pos += nameLength;
						int fileLength = _data[_pos++];
						image.File = Encoding.UTF8.GetString( _data, _pos, Math.Min( fileLength, next - _pos ) ).TrimEnd( '\0' );
						Images[image.Id] = image;
						break;
					}
				}
			}
			catch ( IndexOutOfRangeException ) { }
			catch ( ArgumentException ) { }

			_pos = next;
		}

		if ( frame.Count > 0 ) clip.Frames.Add( frame );
	}

	/// <summary>Whether a block of timeline script holds a plain "stop here".</summary>
	bool HasStop( int start, int end )
	{
		int p = start;
		while ( p < end )
		{
			int op = _data[p++];
			if ( op == 0 ) break;
			if ( op == 0x07 ) return true;
			if ( op >= 0x80 )
			{
				if ( p + 2 > end ) break;
				int length = BitConverter.ToUInt16( _data, p );
				// Function bodies follow their header; a stop inside one is not a stop of this frame.
				if ( op == 0x9B || op == 0x8E ) return false;
				p += 2 + length;
			}
		}
		return false;
	}

	Placement ReadPlace( bool extended, int end )
	{
		int flags = _data[_pos++];
		int flags2 = extended ? _data[_pos++] : 0;
		var place = new Placement { Move = (flags & 1) != 0, Depth = U16() };

		if ( extended && ((flags2 & 8) != 0 || ((flags2 & 16) != 0 && (flags & 2) != 0)) ) String();
		if ( (flags & 2) != 0 ) place.Character = U16();
		if ( (flags & 4) != 0 ) place.Matrix = ReadMatrix();
		if ( (flags & 8) != 0 ) place.Multiply = ReadColorTransform();
		if ( (flags & 16) != 0 ) place.Ratio = U16();
		if ( (flags & 32) != 0 ) place.Name = String();
		if ( (flags & 64) != 0 ) place.ClipDepth = U16();
		return place;
	}

	void ReadText()
	{
		var text = new TextField { Id = U16() };
		ReadRect( out text.MinX, out text.MinY, out text.MaxX, out text.MaxY );
		int a = _data[_pos++], b = _data[_pos++];
		bool hasText = (a & 0x80) != 0, hasColor = (a & 4) != 0, hasMax = (a & 2) != 0, hasFont = (a & 1) != 0;
		bool hasClass = (b & 0x80) != 0, hasLayout = (b & 0x20) != 0;

		if ( hasFont ) U16();
		if ( hasClass ) String();
		if ( hasFont ) text.Height = U16();
		if ( hasColor ) text.Color = ReadColor( true );
		if ( hasMax ) U16();
		if ( hasLayout ) { text.Align = _data[_pos++]; _pos += 8; }
		text.Variable = String();
		if ( hasText ) text.Text = String();
		Texts[text.Id] = text;
	}

	void ReadShape( int version )
	{
		var shape = new Shape { Id = U16() };
		ReadRect( out shape.MinX, out shape.MinY, out shape.MaxX, out shape.MaxY );
		if ( version == 4 )
		{
			ReadRect( out _, out _, out _, out _ );
			_pos++;
		}

		int fillBase = 0, lineBase = 0;
		ReadStyles( shape, version );

		_bitPos = 0;
		int fillBits = (int)Bits( 4 ), lineBits = (int)Bits( 4 );
		int fill0 = 0, fill1 = 0, line = 0;
		float x = 0, y = 0;

		void Add( Edge edge )
		{
			if ( fill1 > 0 && fillBase + fill1 <= shape.Fills.Count ) shape.FillEdges[fillBase + fill1 - 1].Add( edge );
			if ( fill0 > 0 && fillBase + fill0 <= shape.Fills.Count )
			{
				// The fill on the other side sees the edge running the opposite way.
				var back = edge;
				(back.X0, back.Y0, back.X1, back.Y1) = (edge.X1, edge.Y1, edge.X0, edge.Y0);
				shape.FillEdges[fillBase + fill0 - 1].Add( back );
			}
			if ( line > 0 && lineBase + line <= shape.Lines.Count ) shape.LineEdges[lineBase + line - 1].Add( edge );
		}

		while ( true )
		{
			if ( Bits( 1 ) == 0 )
			{
				int flags = (int)Bits( 5 );
				if ( flags == 0 ) break;

				if ( (flags & 1) != 0 )
				{
					int n = (int)Bits( 5 );
					x = SBits( n );
					y = SBits( n );
				}
				if ( (flags & 2) != 0 ) fill0 = (int)Bits( fillBits );
				if ( (flags & 4) != 0 ) fill1 = (int)Bits( fillBits );
				if ( (flags & 8) != 0 ) line = (int)Bits( lineBits );
				if ( (flags & 16) != 0 )
				{
					Align();
					fillBase = shape.Fills.Count;
					lineBase = shape.Lines.Count;
					ReadStyles( shape, version );
					_bitPos = 0;
					fillBits = (int)Bits( 4 );
					lineBits = (int)Bits( 4 );
					fill0 = fill1 = line = 0;
				}
			}
			else if ( Bits( 1 ) == 1 )
			{
				int n = (int)Bits( 4 ) + 2;
				float dx = 0, dy = 0;
				if ( Bits( 1 ) == 1 ) { dx = SBits( n ); dy = SBits( n ); }
				else if ( Bits( 1 ) == 1 ) dy = SBits( n );
				else dx = SBits( n );

				Add( new Edge { X0 = x, Y0 = y, X1 = x + dx, Y1 = y + dy } );
				x += dx; y += dy;
			}
			else
			{
				int n = (int)Bits( 4 ) + 2;
				float cx = x + SBits( n ), cy = y + SBits( n );
				float ax = cx + SBits( n ), ay = cy + SBits( n );
				Add( new Edge { X0 = x, Y0 = y, Cx = cx, Cy = cy, X1 = ax, Y1 = ay, Curve = true } );
				x = ax; y = ay;
			}
		}

		Align();
		Shapes[shape.Id] = shape;
	}

	void ReadStyles( Shape shape, int version )
	{
		int count = _data[_pos++];
		if ( count == 255 && version >= 2 ) count = U16();
		for ( int i = 0; i < count; i++ )
		{
			shape.Fills.Add( ReadFill( version ) );
			shape.FillEdges.Add( new List<Edge>() );
		}

		count = _data[_pos++];
		if ( count == 255 ) count = U16();
		for ( int i = 0; i < count; i++ )
		{
			var style = new LineStyle { Width = U16() };
			if ( version == 4 )
			{
				int a = _data[_pos++];
				_pos++;
				if ( ((a >> 4) & 3) == 2 ) U16();
				if ( (a & 8) != 0 ) style.Color = ReadFill( version ).Color;
				else style.Color = ReadColor( true );
			}
			else style.Color = ReadColor( version >= 3 );

			shape.Lines.Add( style );
			shape.LineEdges.Add( new List<Edge>() );
		}
	}

	FillStyle ReadFill( int version )
	{
		var fill = new FillStyle();
		int type = _data[_pos++];
		bool alpha = version >= 3;

		if ( type == 0 )
		{
			fill.Color = ReadColor( alpha );
		}
		else if ( type is 0x10 or 0x12 or 0x13 )
		{
			fill.Kind = type == 0x10 ? FillKind.Linear : FillKind.Radial;
			fill.Matrix = ReadMatrix();
			int count = _data[_pos++] & 15;
			fill.Stops = new float[count];
			fill.StopColors = new Rgba[count];
			for ( int i = 0; i < count; i++ )
			{
				fill.Stops[i] = _data[_pos++] / 255f;
				fill.StopColors[i] = ReadColor( alpha );
			}
			if ( type == 0x13 ) _pos += 2;
			fill.Color = count > 0 ? fill.StopColors[0] : Rgba.White;
		}
		else if ( type >= 0x40 && type <= 0x43 )
		{
			fill.Kind = FillKind.Bitmap;
			fill.Bitmap = U16();
			fill.Matrix = ReadMatrix();
			fill.Color = Rgba.White;
		}

		return fill;
	}

	Rgba ReadColor( bool alpha )
	{
		var color = new Rgba { R = _data[_pos] / 255f, G = _data[_pos + 1] / 255f, B = _data[_pos + 2] / 255f, A = 1f };
		_pos += 3;
		if ( alpha ) color.A = _data[_pos++] / 255f;
		return color;
	}

	Affine ReadMatrix()
	{
		_bitPos = 0;
		var m = Affine.Identity;
		if ( Bits( 1 ) == 1 )
		{
			int n = (int)Bits( 5 );
			m.A = SBits( n ) / 65536f;
			m.D = SBits( n ) / 65536f;
		}
		if ( Bits( 1 ) == 1 )
		{
			int n = (int)Bits( 5 );
			m.B = SBits( n ) / 65536f;
			m.C = SBits( n ) / 65536f;
		}
		int t = (int)Bits( 5 );
		m.Tx = SBits( t );
		m.Ty = SBits( t );
		Align();
		return m;
	}

	Rgba ReadColorTransform()
	{
		_bitPos = 0;
		bool add = Bits( 1 ) == 1, multiply = Bits( 1 ) == 1;
		int n = (int)Bits( 4 );
		var color = Rgba.White;
		if ( multiply )
		{
			color.R = SBits( n ) / 256f;
			color.G = SBits( n ) / 256f;
			color.B = SBits( n ) / 256f;
			color.A = SBits( n ) / 256f;
		}
		if ( add )
		{
			// Added colour: there is no texture colour to add to once a shape is tinted, so fold it in as a lift.
			color.R = Math.Clamp( color.R + SBits( n ) / 255f, 0f, 1f );
			color.G = Math.Clamp( color.G + SBits( n ) / 255f, 0f, 1f );
			color.B = Math.Clamp( color.B + SBits( n ) / 255f, 0f, 1f );
			color.A = Math.Clamp( color.A + SBits( n ) / 255f, 0f, 1f );
		}
		Align();
		return color;
	}

	void ReadRect( out float x0, out float y0, out float x1, out float y1 )
	{
		_bitPos = 0;
		int n = (int)Bits( 5 );
		x0 = SBits( n ); x1 = SBits( n ); y0 = SBits( n ); y1 = SBits( n );
		Align();
	}

	int U16() { int v = BitConverter.ToUInt16( _data, _pos ); _pos += 2; return v; }
	uint U32() { uint v = BitConverter.ToUInt32( _data, _pos ); _pos += 4; return v; }

	string String()
	{
		int start = _pos;
		while ( _pos < _data.Length && _data[_pos] != 0 ) _pos++;
		string text = Encoding.UTF8.GetString( _data, start, _pos - start );
		_pos++;
		return text;
	}

	uint Bits( int count )
	{
		uint value = 0;
		for ( int i = 0; i < count; i++ )
		{
			value = (value << 1) | (uint)((_data[_pos] >> (7 - _bitPos)) & 1);
			if ( ++_bitPos == 8 ) { _bitPos = 0; _pos++; }
		}
		return value;
	}

	int SBits( int count )
	{
		if ( count == 0 ) return 0;
		int value = (int)Bits( count );
		int shift = 32 - count;
		return (value << shift) >> shift;
	}

	void Align()
	{
		if ( _bitPos != 0 ) { _bitPos = 0; _pos++; }
	}

	static byte[] DecodeLossless( byte[] raw, int w, int h, int fmt, int paletteCount, bool alpha )
	{
		if ( raw is null ) return null;
		var rgba = new byte[w * h * 4];
		int p = 0;

		if ( fmt == 3 )
		{
			int bpp = alpha ? 4 : 3;
			var pal = new byte[paletteCount * 4];
			for ( int i = 0; i < paletteCount && p + bpp <= raw.Length; i++ )
			{
				pal[i * 4] = raw[p++];
				pal[i * 4 + 1] = raw[p++];
				pal[i * 4 + 2] = raw[p++];
				pal[i * 4 + 3] = alpha && p < raw.Length ? raw[p++] : (byte)255;
			}
			int rowPad = (4 - w % 4) % 4;
			for ( int y = 0; y < h; y++ )
			{
				for ( int x = 0; x < w; x++ )
				{
					int idx = p < raw.Length ? raw[p++] : 0;
					int at = (y * w + x) * 4;
					int pi = Math.Min( idx, paletteCount - 1 ) * 4;
					rgba[at] = pal[pi]; rgba[at + 1] = pal[pi + 1]; rgba[at + 2] = pal[pi + 2]; rgba[at + 3] = pal[pi + 3];
				}
				p += rowPad;
			}
		}
		else if ( fmt == 4 )
		{
			for ( int i = 0; i < w * h && p + 1 < raw.Length; i++ )
			{
				int px = (raw[p] << 8) | raw[p + 1]; p += 2;
				rgba[i * 4] = (byte)((px >> 10 & 0x1F) * 255 / 31);
				rgba[i * 4 + 1] = (byte)((px >> 5 & 0x1F) * 255 / 31);
				rgba[i * 4 + 2] = (byte)((px & 0x1F) * 255 / 31);
				rgba[i * 4 + 3] = 255;
			}
		}
		else if ( fmt == 5 )
		{
			for ( int i = 0; i < w * h && p + 3 < raw.Length; i++ )
			{
				byte a = alpha ? raw[p] : (byte)255;
				rgba[i * 4] = raw[p + 1];
				rgba[i * 4 + 1] = raw[p + 2];
				rgba[i * 4 + 2] = raw[p + 3];
				rgba[i * 4 + 3] = a;
				p += 4;
			}
		}

		return rgba;
	}
}
