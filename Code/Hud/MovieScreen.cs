using System;
using Sandbox;
using Sandbox.Rendering;
using CrysisMount.Formats;
using static CrysisMount.Formats.GfxFile;

namespace CrysisMount.Hud;

/// <summary>
/// Shows a part of one of the installed game's vector movies on the screen. The movie is read out of the
/// game's own files when it is first wanted and painted as it stands; nothing of it is kept anywhere else.
/// </summary>
public sealed class MovieScreen
{
	public GfxFile Movie { get; private set; }
	public MovieClip Root { get; private set; }

	/// <summary>Hold the movie as it stands instead of playing it on: for a picture that is costly to paint and has no need to move.</summary>
	public bool Still { get; set; }

	/// <summary>
	/// How finely the picture is painted against the size it is shown at: 1 paints every pixel of the screen,
	/// a half paints a quarter as many and stretches them. For large pictures that are only up for a moment.
	/// </summary>
	public float Detail { get; set; } = 1f;

	/// <summary>The part of the screen the picture last painted anything into; null before it is painted or when it is empty.</summary>
	public Rect? Ink { get; private set; }

	/// <summary>The middle of the clear part the picture leaves inside itself, when it leaves one.</summary>
	public Vector2? Opening { get; private set; }

	MovieRaster _raster;
	Texture _texture;
	bool _stale = true;
	float _owed;
	RealTimeSince _sinceStep;
	RealTimeSince _sincePaint = 10f;

	/// <summary>Open a movie by its path in the game's files. Null when the game has no such file or it can't be read.</summary>
	public static MovieScreen Open( string file )
	{
		var mount = GameMount.Current;
		if ( mount is null ) return null;

		try
		{
			var data = mount.ReadFile( file );
			var movie = data is null ? null : GfxFile.Read( data );
			if ( movie is null || movie.Root.Frames.Count == 0 ) return null;

			// Pictures the movie keeps outside itself are the game's own textures beside the movie, under the same
			// name with the game's texture ending in place of the one they were drawn in.
			string folder = System.IO.Path.GetDirectoryName( file )?.Replace( '\\', '/' ) ?? "";
			foreach ( var image in movie.Images.Values )
			{
				if ( image.Rgba is not null || string.IsNullOrEmpty( image.File ) ) continue;
				var name = System.IO.Path.ChangeExtension( image.File.Replace( '\\', '/' ), ".dds" );
				var rgba = mount.ReadPicture( string.IsNullOrEmpty( folder ) ? name : $"{folder}/{name}", out int width, out int height );
				if ( rgba is null ) continue;
				// The movie places the picture at the size it was drawn in; a texture of another size is fitted to it.
				int wide = image.Width > 0 ? image.Width : width, high = image.Height > 0 ? image.Height : height;
				if ( wide != width || high != height )
				{
					var fitted = new byte[wide * high * 4];
					for ( int y = 0; y < high; y++ )
						for ( int x = 0; x < wide; x++ )
							Array.Copy( rgba, ( ( y * height / high ) * width + x * width / wide ) * 4, fitted, ( y * wide + x ) * 4, 4 );
					rgba = fitted;
				}
				image.Rgba = rgba;
				image.Width = wide;
				image.Height = high;
			}
			// Its words are set in the game's own letters, from the movie or the font movies it takes them from.
			MovieFonts.Resolve( movie, file );
			return new MovieScreen { Movie = movie, Root = new MovieClip( movie, movie.Root ) };
		}
		catch ( Exception e )
		{
			Log.Warning( $"Crysis: couldn't read the screen {file}: {e.Message}" );
			return null;
		}
	}

	/// <summary>Say that something was changed by hand, so the picture is painted again.</summary>
	public void Touch() => _stale = true;

	/// <summary>
	/// Draw the part of the movie's stage inside <paramref name="stage"/> (in the movie's pixels) into
	/// <paramref name="screen"/>. The movie plays on at its own pace.
	/// </summary>
	public void Draw( HudPainter hud, Rect stage, Rect screen, float opacity = 1f )
	{
		float fine = Math.Clamp( Detail, 0.2f, 1f );
		int width = Math.Clamp( (int)MathF.Ceiling( screen.Width * fine ), 1, 2048 ), height = Math.Clamp( (int)MathF.Ceiling( screen.Height * fine ), 1, 2048 );
		if ( _raster is null || _raster.Width != width || _raster.Height != height )
		{
			_raster = new MovieRaster( width, height ).For( Movie );
			_texture = Texture.Create( width, height, ImageFormat.RGBA8888 ).WithName( "crytek_movie" ).WithDynamicUsage().WithData( _raster.Pixels ).Finish();
			_stale = true;
		}

		// The movie keeps its own pace by the clock, however often it is drawn: a slow frame is caught up on rather
		// than played slowly. A screen that wasn't drawn for a while picks up where it was left.
		float since = _sinceStep;
		_sinceStep = 0f;
		_owed += ( since > 0.25f ? 1f / 60f : since ) * MathF.Max( Movie.FrameRate, 1f );
		int steps = Math.Min( (int)_owed, 12 );
		_owed -= (int)_owed;
		for ( int i = 0; i < steps && !Still; i++ )
			if ( Root.Step() ) _stale = true;

		// Painting is the costly part, so a picture that keeps changing is still only painted so often.
		if ( _stale && _sincePaint > 0.04f )
		{
			// The movie measures in twentieths of its pixels.
			float sx = width / ( stage.Width * 20f ), sy = height / ( stage.Height * 20f );
			_raster.Paint( Root, new Affine { A = sx, D = sy, Tx = -stage.Left * 20f * sx, Ty = -stage.Top * 20f * sy } );
			_texture.Update( _raster.Pixels, 0, 0, width, height );

			// Where the picture has anything in it, in pixels of the screen.
			int x0 = width, y0 = height, x1 = -1, y1 = -1;
			for ( int y = 0; y < height; y += 2 )
				for ( int x = 0; x < width; x += 2 )
				{
					if ( _raster.Pixels[( y * width + x ) * 4 + 3] < 12 ) continue;
					if ( x < x0 ) x0 = x;
					if ( x > x1 ) x1 = x;
					if ( y < y0 ) y0 = y;
					if ( y > y1 ) y1 = y;
				}
			Ink = x1 < 0 ? null : new Rect( screen.Left + x0 / fine, screen.Top + y0 / fine, ( x1 - x0 + 2 ) / fine, ( y1 - y0 + 2 ) / fine );

			// The middle of whatever the picture leaves open inside itself, such as the round of a scope.
			double sumX = 0, sumY = 0; long open = 0;
			for ( int y = y0; y <= y1; y += 2 )
				for ( int x = x0; x <= x1; x += 2 )
				{
					if ( _raster.Pixels[( y * width + x ) * 4 + 3] >= 12 ) continue;
					sumX += x; sumY += y; open++;
				}
			Opening = open < 50 ? null : new Vector2( screen.Left + (float)( sumX / open ) / fine, screen.Top + (float)( sumY / open ) / fine );
			_stale = false;
			_sincePaint = 0f;
		}

		hud.DrawTexture( _texture, screen, Color.White.WithAlpha( opacity ) );

		foreach ( var text in _raster.Texts )
		{
			// The movie's text boxes keep a margin of two of its pixels inside their edge, and their words start at the top.
			float margin = 2f * screen.Height / MathF.Max( 1f, stage.Height );
			var box = new Rect( screen.Left + text.X / fine + margin, screen.Top + text.Y / fine + margin, MathF.Max( 1f, text.Width / fine - margin * 2f ), MathF.Max( 1f, text.Height / fine - margin * 2f ) );
			var flags = ( text.Align == 1 ? TextFlag.Right : text.Align == 2 ? TextFlag.CenterHorizontally : TextFlag.Left ) | TextFlag.Top;
			var color = new Color( text.Color.R, text.Color.G, text.Color.B, text.Color.A * opacity );
			// Letters the game's files don't keep it takes from the system by the font's name, as is done here.
			var scope = new TextRendering.Scope( text.Text, color, MathF.Max( 6f, text.Size / fine * 0.92f ), text.Font ?? "Arial", text.Bold ? 700 : 400 );
			hud.DrawText( scope, box, flags );
		}
	}
}
