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
		/// <summary>The font its words are drawn in, by the movie's id for it; -1 for none.</summary>
		public int Font = -1;
		public bool WordWrap, Multiline;
		/// <summary>Space kept at its left and right, the first line's indent and the gap between lines, all in twips.</summary>
		public float LeftMargin, RightMargin, Indent, Leading;
	}

	/// <summary>
	/// A font the movie carries: the outline of each letter as a shape, which letter each stands for, and how far
	/// each moves the pen. Outlines are in the font's own units, <see cref="Em"/> to its height.
	/// </summary>
	public sealed class Font
	{
		public int Id;
		public string Name;
		public bool Bold, Italic;
		public float Em = 1024f, Ascent, Descent, Leading;
		public Shape[] Glyphs;
		public float[] Advances;
		public Dictionary<int, int> Index = new();
		/// <summary>Which letter each glyph stands for, by the glyph's place in the font.</summary>
		public int[] Codes;

		/// <summary>Whether the letters have outlines at all: a font can stand in for one kept in another movie.</summary>
		public bool HasOutlines
		{
			get
			{
				if ( Glyphs is null ) return false;
				foreach ( var glyph in Glyphs ) if ( glyph is not null && glyph.FillEdges.Count > 0 && glyph.FillEdges[0].Count > 0 ) return true;
				return false;
			}
		}
	}

	/// <summary>Words fixed in the movie: runs of glyphs of a font, each placed by the movie's tools.</summary>
	public sealed class StaticText
	{
		public int Id;
		public Affine Matrix;
		public List<TextRun> Runs = new();
	}

	public sealed class TextRun
	{
		public int Font;
		public Rgba Color = Rgba.White;
		public float X, Y, Height;
		public List<(int Glyph, float Advance)> Glyphs = new();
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
	public Dictionary<int, Font> Fonts = new();
	public Dictionary<int, StaticText> Statics = new();
	/// <summary>For each font its text is set in, the font that has the letters' outlines: its own or one from another movie.</summary>
	public Dictionary<int, Font> Lettering = new();

	/// <summary>What the movie takes from other movies: its id for each, and the movie and name it comes under there.</summary>
	public Dictionary<int, (string File, string Name)> Imports = new();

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
					case 11: case 33:
						ReadStatic( code == 33, next );
						break;
					case 48: case 75:
						ReadFont( code == 75, next );
						break;
					case 57: case 71:
					{
						string file = String();
						if ( code == 71 ) _pos += 2;
						int count = U16();
						for ( int i = 0; i < count; i++ ) { int id = U16(); Imports[id] = (file, String()); }
						break;
					}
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
					// The GFx exporter's pictures kept outside the movie, under their own file name beside it.
					case 1001:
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

		text.WordWrap = (a & 0x40) != 0;
		text.Multiline = (a & 0x20) != 0;
		if ( hasFont ) text.Font = U16();
		if ( hasClass ) String();
		if ( hasFont ) text.Height = U16();
		if ( hasColor ) text.Color = ReadColor( true );
		if ( hasMax ) U16();
		if ( hasLayout )
		{
			text.Align = _data[_pos++];
			text.LeftMargin = U16();
			text.RightMargin = U16();
			text.Indent = U16();
			text.Leading = (short)U16();
		}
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

		ReadStyles( shape, version );
		ReadRecords( shape, version, false );
		Shapes[shape.Id] = shape;
	}

	/// <summary>
	/// The edges of a shape, or of one letter of a font: a letter has no styles of its own and is filled with its one fill.
	/// </summary>
	void ReadRecords( Shape shape, int version, bool letter )
	{
		int fillBase = 0, lineBase = 0;
		if ( letter )
		{
			shape.Fills.Add( new FillStyle { Color = Rgba.White } );
			shape.FillEdges.Add( new List<Edge>() );
		}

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
				if ( (flags & 16) != 0 && !letter )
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
	}

	void ReadStatic( bool alpha, int end )
	{
		var text = new StaticText { Id = U16() };
		ReadRect( out _, out _, out _, out _ );
		text.Matrix = ReadMatrix();
		int glyphBits = _data[_pos++], advanceBits = _data[_pos++];

		TextRun last = null;
		while ( _pos < end )
		{
			int flags = _data[_pos++];
			if ( flags == 0 ) break;

			var run = new TextRun();
			if ( last is not null ) { run.Font = last.Font; run.Color = last.Color; run.Height = last.Height; run.Y = last.Y; run.X = float.NaN; }
			if ( (flags & 8) != 0 ) run.Font = U16();
			if ( (flags & 4) != 0 ) run.Color = ReadColor( alpha );
			if ( (flags & 1) != 0 ) run.X = (short)U16();
			if ( (flags & 2) != 0 ) run.Y = (short)U16();
			if ( (flags & 8) != 0 ) run.Height = U16();
			int count = _data[_pos++];
			_bitPos = 0;
			for ( int i = 0; i < count; i++ )
			{
				int glyph = (int)Bits( glyphBits );
				float advance = SBits( advanceBits );
				run.Glyphs.Add( (glyph, advance) );
			}
			Align();
			text.Runs.Add( run );
			last = run;
		}

		Statics[text.Id] = text;
	}

	void ReadFont( bool third, int end )
	{
		var font = new Font { Id = U16() };
		int flags = _data[_pos++];
		_pos++;
		int nameLength = _data[_pos++];
		font.Name = Encoding.UTF8.GetString( _data, _pos, nameLength ).TrimEnd( '\0' );
		_pos += nameLength;
		font.Bold = (flags & 1) != 0;
		font.Italic = (flags & 2) != 0;
		bool layout = (flags & 0x80) != 0, wideOffsets = (flags & 8) != 0, wideCodes = (flags & 4) != 0;
		// The third kind keeps its outlines twenty times finer, as twips are to pixels.
		font.Em = third ? 1024f * 20f : 1024f;

		int count = U16();
		int table = _pos;
		font.Glyphs = new Shape[count];
		font.Codes = new int[count];

		// A font whose outlines the exporter took out keeps only which letters it has: the first place would be
		// past its own table of places if it had one.
		int first = count == 0 ? 0 : wideOffsets ? (int)BitConverter.ToUInt32( _data, _pos ) : BitConverter.ToUInt16( _data, _pos );
		bool stripped = count > 0 && first != count * ( wideOffsets ? 4 : 2 ) + ( wideOffsets ? 4 : 2 );
		if ( stripped )
		{
			for ( int i = 0; i < count; i++ ) font.Glyphs[i] = new Shape();
		}
		else
		{
			var offsets = new int[count];
			for ( int i = 0; i < count; i++ ) offsets[i] = wideOffsets ? (int)U32() : U16();
			// After the outlines' places, where the table of which letter each stands for begins.
			int codesAt = table + ( wideOffsets ? (int)U32() : U16() );

			for ( int i = 0; i < count; i++ )
			{
				_pos = table + offsets[i];
				var glyph = new Shape();
				try { ReadRecords( glyph, third ? 3 : 2, true ); }
				catch ( IndexOutOfRangeException ) { }
				font.Glyphs[i] = glyph;
			}
			_pos = codesAt;
		}

		for ( int i = 0; i < count; i++ )
		{
			int code = wideCodes ? U16() : _data[_pos++];
			font.Codes[i] = code;
			font.Index.TryAdd( code, i );
		}

		if ( layout && _pos + 6 <= end )
		{
			font.Ascent = U16();
			font.Descent = U16();
			font.Leading = (short)U16();
			font.Advances = new float[count];
			for ( int i = 0; i < count && _pos + 2 <= end; i++ ) font.Advances[i] = (short)U16();
		}

		Fonts[font.Id] = font;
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
