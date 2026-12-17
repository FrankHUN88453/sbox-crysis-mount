using System;
using System.Collections.Generic;
using CrysisMount.Formats;
using static CrysisMount.Formats.GfxFile;

namespace CrysisMount.Hud;

/// <summary>
/// Paints a playing clip of one of the game's vector movies into a picture: its filled outlines, its strokes
/// and its masks. Text is not painted; where each piece of text goes is noted for whoever shows the picture.
/// </summary>
public sealed class MovieRaster
{
	public struct TextSpot
	{
		public string Text;
		public float X, Y, Width, Height, Size;
		public Rgba Color;
		public int Align;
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
		Array.Clear( _main );
		Texts.Clear();
		_target = _main;
		PaintClip( clip, place, Rgba.White );

		for ( int i = 0; i < Width * Height; i++ )
		{
			float a = Math.Clamp( _main[i * 4 + 3], 0f, 1f );
			float inv = a > 0.001f ? 1f / a : 0f;
			Pixels[i * 4] = (byte)Math.Clamp( _main[i * 4] * inv * 255f, 0f, 255f );
			Pixels[i * 4 + 1] = (byte)Math.Clamp( _main[i * 4 + 1] * inv * 255f, 0f, 255f );
			Pixels[i * 4 + 2] = (byte)Math.Clamp( _main[i * 4 + 2] * inv * 255f, 0f, 255f );
			Pixels[i * 4 + 3] = (byte)( a * 255f );
		}
	}

	float[] Borrow()
	{
		var buffer = _spare.Count > 0 ? _spare.Pop() : new float[Width * Height * 4];
		Array.Clear( buffer );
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
			for ( int i = 0; i < Width * Height; i++ )
			{
				float keep = Math.Clamp( maskPicture[i * 4 + 3], 0f, 1f );
				if ( keep <= 0f || masked[i * 4 + 3] <= 0f ) continue;
				float a = masked[i * 4 + 3] * keep;
				_target[i * 4] = masked[i * 4] * keep + _target[i * 4] * ( 1f - a );
				_target[i * 4 + 1] = masked[i * 4 + 1] * keep + _target[i * 4 + 1] * ( 1f - a );
				_target[i * 4 + 2] = masked[i * 4 + 2] * keep + _target[i * 4 + 2] * ( 1f - a );
				_target[i * 4 + 3] = a + _target[i * 4 + 3] * ( 1f - a );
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

			// Text keeps upright; where its box lands and how tall its letters come out is what is passed on.
			float x0 = here.A * text.MinX + here.C * text.MinY + here.Tx, y0 = here.B * text.MinX + here.D * text.MinY + here.Ty;
			float x1 = here.A * text.MaxX + here.C * text.MaxY + here.Tx, y1 = here.B * text.MaxX + here.D * text.MaxY + here.Ty;
			float tall = MathF.Sqrt( here.C * here.C + here.D * here.D ) * ( text.Height > 0f ? text.Height : 240f );
			Texts.Add( new TextSpot
			{
				Text = shown, X = MathF.Min( x0, x1 ), Y = MathF.Min( y0, y1 ), Width = MathF.Abs( x1 - x0 ), Height = MathF.Abs( y1 - y0 ), Size = tall,
				Color = new Rgba { R = text.Color.R * shade.R, G = text.Color.G * shade.G, B = text.Color.B * shade.B, A = text.Color.A * shade.A },
				Align = AlignOf( text ),
			} );
		}
	}

	GfxFile _movie;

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
					int sx = Math.Clamp( (int)(gx / 20f), 0, bmpW - 1 ), sy2 = Math.Clamp( (int)(gy / 20f), 0, bmpH - 1 );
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
