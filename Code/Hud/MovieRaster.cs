using System;
using System.Collections.Generic;
using CrysisMount.Formats;
using static CrysisMount.Formats.GfxFile;

namespace CrysisMount.Hud;

/// <summary>
/// Paints a playing clip of one of the game's vector movies into a picture: its filled outlines, its strokes
/// and its masks, and its text in the game's own letters. Text whose letters the game's files don't have is not painted;
/// where it goes is noted for whoever shows the picture.
/// </summary>
public sealed class MovieRaster
{
	public struct TextSpot
	{
		public string Text;
		public float X, Y, Width, Height, Size;
		public Rgba Color;
		public int Align;
		/// <summary>The font the movie names for it, when its letters aren't in the game's files: the game takes those from the system.</summary>
		public string Font;
		public bool Bold;
	}

	public readonly int Width, Height;

	/// <summary>The picture, four bytes a pixel, colour not yet multiplied by its opacity.</summary>
	public readonly byte[] Pixels;
	public readonly List<TextSpot> Texts = new();

	// Colour multiplied by opacity while painting, so layers add up properly.
	float[] _target;
	readonly float[] _main;
	readonly Stack<float[]> _spare = new();
	readonly List<(float X0, float Y0, float X1, float Y1)> _lines = new();
	readonly List<float> _crossings = new();
	float[] _cover = new float[0];

	/// <summary>
	/// For each picture being painted into, the box of pixels anything was painted in: only that much is cleared,
	/// laid under a mask or handed on, rather than the whole picture every time.
	/// </summary>
	readonly Dictionary<float[], (int X0, int Y0, int X1, int Y1)> _used = new( ReferenceEqualityComparer.Instance );

	/// <summary>The box of the picture handed on last time, which must be handed on again to be emptied.</summary>
	(int X0, int Y0, int X1, int Y1)? _shown;

	void Grow( float[] picture, int x0, int y0, int x1, int y1 )
	{
		x0 = Math.Max( x0, 0 ); y0 = Math.Max( y0, 0 ); x1 = Math.Min( x1, Width - 1 ); y1 = Math.Min( y1, Height - 1 );
		if ( x0 > x1 || y0 > y1 ) return;
		_used[picture] = _used.TryGetValue( picture, out var box )
			? (Math.Min( box.X0, x0 ), Math.Min( box.Y0, y0 ), Math.Max( box.X1, x1 ), Math.Max( box.Y1, y1 ))
			: (x0, y0, x1, y1);
	}

	/// <summary>Empty what was painted into a picture.</summary>
	void Empty( float[] picture )
	{
		if ( !_used.Remove( picture, out var box ) ) return;
		int run = ( box.X1 - box.X0 + 1 ) * 4;
		for ( int y = box.Y0; y <= box.Y1; y++ ) Array.Clear( picture, ( y * Width + box.X0 ) * 4, run );
	}

	public MovieRaster( int width, int height )
	{
		Width = Math.Max( 1, width );
		Height = Math.Max( 1, height );
		Pixels = new byte[Width * Height * 4];
		_main = new float[Width * Height * 4];
	}

	/// <summary>Paint the clip afresh. <paramref name="place"/> takes the movie's own units to pixels of the picture.</summary>
	public void Paint( MovieClip clip, Affine place )
	{
		Empty( _main );
		Texts.Clear();
		_target = _main;
		PaintClip( clip, place, Rgba.White );

		// Handed on is what was painted now and what was painted last time, which is to be emptied.
		(int X0, int Y0, int X1, int Y1)? now = _used.TryGetValue( _main, out var painted ) ? painted : null;
		var hand = now;
		if ( _shown is { } before )
			hand = hand is { } box ? (Math.Min( box.X0, before.X0 ), Math.Min( box.Y0, before.Y0 ), Math.Max( box.X1, before.X1 ), Math.Max( box.Y1, before.Y1 )) : before;
		_shown = now;
		if ( hand is not { } area ) return;

		for ( int y = area.Y0; y <= area.Y1; y++ )
			for ( int i = y * Width + area.X0, end = y * Width + area.X1; i <= end; i++ )
			{
				float a = Math.Clamp( _main[i * 4 + 3], 0f, 1f );
				if ( a <= 0.001f )
				{
					Pixels[i * 4] = Pixels[i * 4 + 1] = Pixels[i * 4 + 2] = Pixels[i * 4 + 3] = 0;
					continue;
				}
				float inv = 1f / a;
				Pixels[i * 4] = (byte)Math.Clamp( _main[i * 4] * inv * 255f, 0f, 255f );
				Pixels[i * 4 + 1] = (byte)Math.Clamp( _main[i * 4 + 1] * inv * 255f, 0f, 255f );
				Pixels[i * 4 + 2] = (byte)Math.Clamp( _main[i * 4 + 2] * inv * 255f, 0f, 255f );
				Pixels[i * 4 + 3] = (byte)( a * 255f );
			}
	}

	float[] Borrow()
	{
		var buffer = _spare.Count > 0 ? _spare.Pop() : new float[Width * Height * 4];
		Empty( buffer );
		return buffer;
	}

	void PaintClip( MovieClip clip, Affine place, Rgba tint )
	{
		MovieClip.Item mask = null;
		float[] behind = null, maskPicture = null;

		void EndMask()
		{
			if ( mask is null ) return;

			// What was painted under the mask shows only where the mask has something.
			var masked = _target;
			_target = behind;
			if ( _used.TryGetValue( masked, out var under ) && _used.TryGetValue( maskPicture, out var cut ) )
			{
				int x0 = Math.Max( under.X0, cut.X0 ), y0 = Math.Max( under.Y0, cut.Y0 ), x1 = Math.Min( under.X1, cut.X1 ), y1 = Math.Min( under.Y1, cut.Y1 );
				if ( x0 <= x1 && y0 <= y1 ) Grow( _target, x0, y0, x1, y1 );
				for ( int y = y0; y <= y1; y++ )
				for ( int i = y * Width + x0, end = y * Width + x1; i <= end; i++ )
			{
				float keep = Math.Clamp( maskPicture[i * 4 + 3], 0f, 1f );
				if ( keep <= 0f || masked[i * 4 + 3] <= 0f ) continue;
				float a = masked[i * 4 + 3] * keep;
				_target[i * 4] = masked[i * 4] * keep + _target[i * 4] * ( 1f - a );
				_target[i * 4 + 1] = masked[i * 4 + 1] * keep + _target[i * 4 + 1] * ( 1f - a );
				_target[i * 4 + 2] = masked[i * 4 + 2] * keep + _target[i * 4 + 2] * ( 1f - a );
				_target[i * 4 + 3] = a + _target[i * 4 + 3] * ( 1f - a );
			}
			}

			_spare.Push( masked );
			_spare.Push( maskPicture );
			mask = null;
		}

		foreach ( var item in clip.Items.Values )
		{
			if ( mask is not null && item.Depth > mask.ClipDepth ) EndMask();
			if ( item.Hidden ) continue;

			var here = item.Matrix.Then( place );
			var shade = new Rgba { R = tint.R * item.Multiply.R, G = tint.G * item.Multiply.G, B = tint.B * item.Multiply.B, A = tint.A * item.Multiply.A };

			if ( item.ClipDepth > 0 && mask is null )
			{
				// A mask is painted apart, solid; what follows up to its depth is painted apart too, then cut by it.
				behind = _target;
				maskPicture = Borrow();
				_target = maskPicture;
				PaintItem( item, here, Rgba.White, true );
				_target = Borrow();
				mask = item;
				continue;
			}

			if ( shade.A <= 0.003f ) continue;
			PaintItem( item, here, shade, false );
		}

		EndMask();
	}

	void PaintItem( MovieClip.Item item, Affine here, Rgba shade, bool solid )
	{
		if ( item.Clip is not null )
		{
			PaintClip( item.Clip, here, shade );
			return;
		}

		var movie = _movie;
		if ( movie.Shapes.TryGetValue( item.Character, out var shape ) )
		{
			PaintShape( shape, here, shade, solid );
		}
		else if ( movie.Texts.TryGetValue( item.Character, out var text ) )
		{
			string shown = item.Text ?? Plain( text.Text );
			if ( string.IsNullOrEmpty( shown ) ) return;

			var color = new Rgba { R = text.Color.R * shade.R, G = text.Color.G * shade.G, B = text.Color.B * shade.B, A = text.Color.A * shade.A };
			if ( !solid && color.A <= 0.003f ) return;
			if ( text.Font >= 0 && movie.Lettering.TryGetValue( text.Font, out var font ) && PaintWords( font, text, shown, here, solid ? Rgba.White : color, solid ) ) return;

			// Text keeps upright; where its box lands and how tall its letters come out is what is passed on.
			float x0 = here.A * text.MinX + here.C * text.MinY + here.Tx, y0 = here.B * text.MinX + here.D * text.MinY + here.Ty;
			float x1 = here.A * text.MaxX + here.C * text.MaxY + here.Tx, y1 = here.B * text.MaxX + here.D * text.MaxY + here.Ty;
			float tall = MathF.Sqrt( here.C * here.C + here.D * here.D ) * ( text.Height > 0f ? text.Height : 240f );
			Texts.Add( new TextSpot
			{
				Text = shown, X = MathF.Min( x0, x1 ), Y = MathF.Min( y0, y1 ), Width = MathF.Abs( x1 - x0 ), Height = MathF.Abs( y1 - y0 ), Size = tall,
				Color = new Rgba { R = text.Color.R * shade.R, G = text.Color.G * shade.G, B = text.Color.B * shade.B, A = text.Color.A * shade.A },
				Align = AlignOf( text ),
				Font = text.Font >= 0 && movie.Fonts.TryGetValue( text.Font, out var named ) ? named.Name : null,
				Bold = text.Font >= 0 && movie.Fonts.TryGetValue( text.Font, out var heavy ) && heavy.Bold,
			} );
		}
	}

	GfxFile _movie;

	/// <summary>
	/// Sets the words in the font's letters inside the field's box, as the movie lays them out: the field's height is
	/// the letters' size, lines start a margin in and fall by the font's line height, wrapping where the field wraps.
	/// False, and nothing painted, when the font lacks a letter the words need.
	/// </summary>
	bool PaintWords( Font font, TextField text, string words, Affine here, Rgba color, bool solid )
	{
		float size = text.Height > 0f ? text.Height : 240f;
		float scale = size / font.Em;

		int Letter( char c ) => font.Index.TryGetValue( c, out int i ) ? i
			: font.Index.TryGetValue( char.ToUpperInvariant( c ), out i ) ? i : -1;

		float Advance( char c )
		{
			int i = Letter( c );
			if ( i >= 0 && font.Advances is { } advances && i < advances.Length ) return advances[i] * scale;
			if ( i >= 0 && font.Glyphs[i] is { } glyph && glyph.FillEdges.Count > 0 && glyph.FillEdges[0].Count > 0 )
			{
				float right = 0f;
				foreach ( var edge in glyph.FillEdges[0] ) right = MathF.Max( right, MathF.Max( edge.X0, edge.X1 ) );
				return right * scale + size * 0.08f;
			}
			return size * 0.3f;
		}

		foreach ( char c in words )
			if ( !char.IsWhiteSpace( c ) && Letter( c ) < 0 ) return false;

		// The field keeps two pixels clear inside its edge.
		const float gutter = 40f;
		float left = text.MinX + gutter + text.LeftMargin, right = text.MaxX - gutter - text.RightMargin;
		float room = MathF.Max( 1f, right - left );

		var lines = new List<string>();
		foreach ( var paragraph in words.Replace( "\r\n", "\n" ).Split( '\n', '\r' ) )
		{
			if ( !text.WordWrap ) { lines.Add( paragraph ); continue; }

			var line = new System.Text.StringBuilder();
			float width = 0f;
			foreach ( var word in paragraph.Split( ' ' ) )
			{
				float wide = 0f;
				foreach ( char c in word ) wide += Advance( c );
				float space = line.Length > 0 ? Advance( ' ' ) : 0f;
				if ( line.Length > 0 && width + space + wide > room )
				{
					lines.Add( line.ToString() );
					line.Clear();
					width = 0f;
					space = 0f;
				}
				if ( line.Length > 0 ) line.Append( ' ' );
				line.Append( word );
				width += space + wide;
			}
			lines.Add( line.ToString() );
		}

		float ascent = font.Ascent > 0f ? font.Ascent * scale : size * 0.8f;
		float descent = font.Descent > 0f ? font.Descent * scale : size * 0.2f;
		float step = ascent + descent + MathF.Max( 0f, font.Leading * scale ) + text.Leading;
		float baseline = text.MinY + gutter + ascent;
		int align = AlignOf( text );

		for ( int n = 0; n < lines.Count; n++, baseline += step )
		{
			string line = lines[n];
			float width = 0f;
			foreach ( char c in line ) width += Advance( c );

			float pen = align switch
			{
				1 => right - width,
				2 => left + ( room - width ) * 0.5f,
				_ => left + ( n == 0 ? text.Indent : 0f ),
			};

			foreach ( char c in line )
			{
				int i = Letter( c );
				if ( i >= 0 && font.Glyphs[i] is { } glyph && glyph.FillEdges.Count > 0 && glyph.FillEdges[0].Count > 0 )
				{
					var place = new Affine { A = scale, D = scale, Tx = pen, Ty = baseline }.Then( here );
					PaintShape( glyph, place, color, solid );
				}
				pen += Advance( c );
			}
		}

		return true;
	}

	/// <summary>Paint a clip of this movie. Set before <see cref="Paint"/>.</summary>
	public MovieRaster For( GfxFile movie )
	{
		_movie = movie;
		return this;
	}

	static int AlignOf( TextField text )
	{
		if ( text.Text is { } html )
		{
			if ( html.Contains( "align=\"right\"", StringComparison.OrdinalIgnoreCase ) ) return 1;
			if ( html.Contains( "align=\"center\"", StringComparison.OrdinalIgnoreCase ) ) return 2;
			if ( html.Contains( "align=\"left\"", StringComparison.OrdinalIgnoreCase ) ) return 0;
		}

		return text.Align;
	}

	/// <summary>The words of a piece of the movie's text, without its markup. Words the game looks up by a key keep the key's own wording.</summary>
	public static string Plain( string text )
	{
		if ( string.IsNullOrEmpty( text ) ) return "";

		var plain = new System.Text.StringBuilder();
		bool tag = false;
		foreach ( char c in text )
		{
			if ( c == '<' ) tag = true;
			else if ( c == '>' ) tag = false;
			else if ( !tag ) plain.Append( c );
		}

		string words = plain.ToString().Trim();
		// A key the game looks up in its text tables shows the words the tables give it.
		if ( words.StartsWith( '@' ) && GameTexts.Find( words ) is { } found ) return found;
		if ( words.StartsWith( "@ui_", StringComparison.OrdinalIgnoreCase ) )
		{
			words = words[4..];
			foreach ( var group in new[] { "wm_", "gd_", "vh_", "menu_" } )
				if ( words.StartsWith( group, StringComparison.OrdinalIgnoreCase ) ) words = words[group.Length..];
		}

		return words;
	}

	void PaintShape( Shape shape, Affine here, Rgba shade, bool solid )
	{
		for ( int i = 0; i < shape.Fills.Count; i++ )
		{
			var edges = shape.FillEdges[i];
			if ( edges.Count == 0 ) continue;

			_lines.Clear();
			foreach ( var edge in edges ) Flatten( edge, here );
			Fill( shape.Fills[i], here, shade, solid );
		}

		for ( int i = 0; i < shape.Lines.Count; i++ )
		{
			var style = shape.Lines[i];
			float scale = MathF.Sqrt( MathF.Abs( here.A * here.D - here.B * here.C ) );
			float half = MathF.Max( 0.5f, style.Width * scale * 0.5f );
			var stroke = new FillStyle { Color = style.Color };

			foreach ( var edge in shape.LineEdges[i] )
			{
				_lines.Clear();
				Flatten( edge, here );
				var run = _lines.ToArray();

				// Each short piece of a stroke is painted as a thin box about it.
				foreach ( var (ax, ay, bx, by) in run )
				{
					float dx = bx - ax, dy = by - ay;
					float length = MathF.Sqrt( dx * dx + dy * dy );
					if ( length < 0.001f ) continue;
					float nx = -dy / length * half, ny = dx / length * half;
					float ex = dx / length * half * 0.5f, ey = dy / length * half * 0.5f;
					_lines.Clear();
					_lines.Add( (ax - ex + nx, ay - ey + ny, bx + ex + nx, by + ey + ny) );
					_lines.Add( (bx + ex + nx, by + ey + ny, bx + ex - nx, by + ey - ny) );
					_lines.Add( (bx + ex - nx, by + ey - ny, ax - ex - nx, ay - ey - ny) );
					_lines.Add( (ax - ex - nx, ay - ey - ny, ax - ex + nx, ay - ey + ny) );
					Fill( stroke, here, shade, solid );
				}
			}
		}
	}

	void Flatten( Edge edge, Affine m )
	{
		float X( float x, float y ) => m.A * x + m.C * y + m.Tx;
		float Y( float x, float y ) => m.B * x + m.D * y + m.Ty;

		float x0 = X( edge.X0, edge.Y0 ), y0 = Y( edge.X0, edge.Y0 );
		float x1 = X( edge.X1, edge.Y1 ), y1 = Y( edge.X1, edge.Y1 );
		if ( !edge.Curve )
		{
			_lines.Add( (x0, y0, x1, y1) );
			return;
		}

		float cx = X( edge.Cx, edge.Cy ), cy = Y( edge.Cx, edge.Cy );
		const int Pieces = 6;
		float px = x0, py = y0;
		for ( int i = 1; i <= Pieces; i++ )
		{
			float t = i / (float)Pieces, u = 1f - t;
			float qx = u * u * x0 + 2f * u * t * cx + t * t * x1;
			float qy = u * u * y0 + 2f * u * t * cy + t * t * y1;
			_lines.Add( (px, py, qx, qy) );
			px = qx; py = qy;
		}
	}

	/// <summary>Fill what the gathered lines enclose, counting a point as inside when an odd number of them lie to its left.</summary>
	void Fill( FillStyle fill, Affine here, Rgba shade, bool solid )
	{
		float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
		foreach ( var (x0, y0, x1, y1) in _lines )
		{
			minX = MathF.Min( minX, MathF.Min( x0, x1 ) ); maxX = MathF.Max( maxX, MathF.Max( x0, x1 ) );
			minY = MathF.Min( minY, MathF.Min( y0, y1 ) ); maxY = MathF.Max( maxY, MathF.Max( y0, y1 ) );
		}

		int left = Math.Max( 0, (int)MathF.Floor( minX ) ), right = Math.Min( Width - 1, (int)MathF.Ceiling( maxX ) );
		int top = Math.Max( 0, (int)MathF.Floor( minY ) ), bottom = Math.Min( Height - 1, (int)MathF.Ceiling( maxY ) );
		if ( left > right || top > bottom ) return;

		int span = right - left + 1;
		if ( _cover.Length < span ) _cover = new float[span];

		bool graded = !solid && fill.Kind is FillKind.Linear or FillKind.Radial && fill.Stops is { Length: > 0 };
		bool bitmap = !solid && fill.Kind == FillKind.Bitmap;
		var back = Affine.Identity;
		if ( graded && !fill.Matrix.Then( here ).Invert( out back ) ) graded = false;

		byte[] bmpPixels = null; int bmpW = 0, bmpH = 0;
		if ( bitmap )
		{
			if ( _movie is not null && _movie.Images.TryGetValue( fill.Bitmap, out var img ) && img.Rgba is not null )
			{
				bmpPixels = img.Rgba; bmpW = img.Width; bmpH = img.Height;
				if ( !fill.Matrix.Then( here ).Invert( out back ) ) bitmap = false;
			}
			else bitmap = false;
		}
		bool plain = !solid && !graded && !bitmap;
		if ( plain && fill.Kind != FillKind.Solid ) return;

		const int Rows = 4;
		Grow( _target, left, top, right, bottom );
		for ( int y = top; y <= bottom; y++ )
		{
			Array.Clear( _cover, 0, span );
			bool any = false;

			for ( int row = 0; row < Rows; row++ )
			{
				float sy = y + ( row + 0.5f ) / Rows;
				_crossings.Clear();
				foreach ( var (x0, y0, x1, y1) in _lines )
				{
					if ( ( y0 <= sy ) == ( y1 <= sy ) ) continue;
					_crossings.Add( x0 + ( sy - y0 ) * ( x1 - x0 ) / ( y1 - y0 ) );
				}

				if ( _crossings.Count < 2 ) continue;
				_crossings.Sort();

				for ( int c = 0; c + 1 < _crossings.Count; c += 2 )
				{
					float from = MathF.Max( _crossings[c], left ), to = MathF.Min( _crossings[c + 1], right + 1 );
					if ( to <= from ) continue;
					any = true;

					int first = (int)MathF.Floor( from ), last = Math.Min( right, (int)MathF.Floor( to ) );
					for ( int x = first; x <= last; x++ )
					{
						float part = MathF.Min( to, x + 1 ) - MathF.Max( from, x );
						if ( part > 0f ) _cover[x - left] += part / Rows;
					}
				}
			}

			if ( !any ) continue;

			for ( int x = left; x <= right; x++ )
			{
				float cover = MathF.Min( 1f, _cover[x - left] );
				if ( cover <= 0.002f ) continue;

				var color = fill.Color;
				if ( graded )
				{
					float px = x + 0.5f, py = y + 0.5f;
					float gx = back.A * px + back.C * py + back.Tx, gy = back.B * px + back.D * py + back.Ty;
					float t = fill.Kind == FillKind.Linear ? ( gx + 16384f ) / 32768f : MathF.Sqrt( gx * gx + gy * gy ) / 16384f;
					color = Grade( fill, Math.Clamp( t, 0f, 1f ) );
				}
				else if ( bitmap )
				{
					float px = x + 0.5f, py = y + 0.5f;
					float gx = back.A * px + back.C * py + back.Tx, gy = back.B * px + back.D * py + back.Ty;
					// The fill's matrix takes the picture's own pixels onto the stage, so going back lands on its pixels.
					int sx = Math.Clamp( (int)gx, 0, bmpW - 1 ), sy2 = Math.Clamp( (int)gy, 0, bmpH - 1 );
					int bi = (sy2 * bmpW + sx) * 4;
					color = new Rgba { R = bmpPixels[bi] / 255f, G = bmpPixels[bi + 1] / 255f, B = bmpPixels[bi + 2] / 255f, A = bmpPixels[bi + 3] / 255f };
				}

				float a = solid ? cover : color.A * shade.A * cover;
				if ( a <= 0.002f ) continue;

				int at = ( y * Width + x ) * 4;
				float r = solid ? 1f : color.R * shade.R, g = solid ? 1f : color.G * shade.G, b = solid ? 1f : color.B * shade.B;
				_target[at] = r * a + _target[at] * ( 1f - a );
				_target[at + 1] = g * a + _target[at + 1] * ( 1f - a );
				_target[at + 2] = b * a + _target[at + 2] * ( 1f - a );
				_target[at + 3] = a + _target[at + 3] * ( 1f - a );
			}
		}
	}

	static Rgba Grade( FillStyle fill, float t )
	{
		var stops = fill.Stops;
		if ( t <= stops[0] ) return fill.StopColors[0];

		for ( int i = 1; i < stops.Length; i++ )
		{
			if ( t > stops[i] ) continue;
			float wide = stops[i] - stops[i - 1];
			float k = wide > 0.0001f ? ( t - stops[i - 1] ) / wide : 1f;
			var a = fill.StopColors[i - 1];
			var b = fill.StopColors[i];
			return new Rgba { R = a.R + ( b.R - a.R ) * k, G = a.G + ( b.G - a.G ) * k, B = a.B + ( b.B - a.B ) * k, A = a.A + ( b.A - a.A ) * k };
		}

		return fill.StopColors[^1];
	}
}
