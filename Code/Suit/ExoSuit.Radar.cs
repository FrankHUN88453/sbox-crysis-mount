using System;
using System.Globalization;
using System.Text.RegularExpressions;
using Sandbox;
using CrysisMount.Hud;
using CrysisMount.Levels;
using static CrysisMount.Formats.GfxFile;

namespace CrysisMount.Suit;

public sealed partial class ExoSuit
{
	/// <summary>
	/// The game's radar and compass (libs/ui/hud_radarcompassstealth.gfx), in the stage's lower left corner. Its
	/// script loads the level's map seen from above into the clip called Map, turns the map about the wearer so that
	/// ahead is up, and slides the compass strip along; that script can't be run here, so this does the same.
	/// </summary>
	const string RadarFile = "libs/ui/hud_radarcompassstealth.gfx";

	/// <summary>How far ahead of the wearer the radar's map reaches to its upper edge, in metres.</summary>
	[ConVar( "crysis_radar_range", Help = "How far the suit radar's map reaches ahead of you, in metres" )]
	public static float RadarRange { get; set; } = 80f;

	/// <summary>The part of the game's stage the radar takes up.</summary>
	static readonly Rect RadarStage = new( -10f, 560f, 210f, 180f );

	MovieScreen _radarBack, _radarFront;
	RealTimeSince _radarTried = 100f;

	// What the radar's script measures by: where the map shows, where the wearer is drawn, how the strip is laid out.
	Affine _rootPlace, _rootBack;
	MovieClip.Item _compass;
	float _markX, _markY, _mapHalfHeight;
	float _compassCentre, _compassFirstNorth, _compassPerDegree = 1f;

	// The map as it is painted under the radar's frame, at the size it is shown at.
	Texture _mapTexture;
	byte[] _mapPixels, _mapMask;
	int _mapWidth, _mapHeight;
	RealTimeSince _sinceMapPaint = 10f;

	/// <summary>
	/// A picture of the ground seen from above with north up, and the stretch of the game's world it covers:
	/// x from <see cref="West"/> to <see cref="East"/> and y from <see cref="South"/> to <see cref="North"/>, in metres.
	/// </summary>
	sealed class GroundPicture
	{
		public byte[] Rgba;
		public int Width, Height;
		public float West, East, South, North;
		public bool Taken;

		/// <summary>Whether the picture's top row is its north edge. The game's level maps run the other way: south at the top.</summary>
		public bool NorthUp = true;
	}

	GroundPicture _ground;
	string _groundLevel;
	RealTimeSince _sinceLevelLook = 100f;
	LevelMark _level;
	GameObject _skyCamera;
	RealTimeSince _sinceSnapshot = 100f;

	bool OpenRadar()
	{
		if ( _radarFront is not null ) return true;
		if ( _radarTried < 5f ) return false;
		_radarTried = 0f;

		_radarBack = MovieScreen.Open( RadarFile );
		_radarFront = MovieScreen.Open( RadarFile );
		if ( _radarBack is null || _radarFront is null )
		{
			_radarBack = _radarFront = null;
			return false;
		}

		var rootItem = _radarFront.Root.Find( "Root" );
		var root = rootItem?.Clip;
		if ( root is null )
		{
			_radarBack = _radarFront = null;
			return false;
		}
		_rootPlace = rootItem.Matrix;
		_rootPlace.Invert( out _rootBack );

		// The map shows through the shape that masks it; the wearer's mark is the small shape laid over it.
		var mapArea = root.Find( "MapArea" );
		MovieClip.Item mask = null;
		foreach ( var item in root.Items.Values )
			if ( item.ClipDepth > 0 && mapArea is not null && item.Depth < mapArea.Depth && item.ClipDepth >= mapArea.Depth ) { mask = item; break; }

		var movie = _radarFront.Movie;
		if ( mask is not null && movie.Shapes.TryGetValue( mask.Character, out var maskShape ) )
		{
			_mapHalfHeight = ( maskShape.MaxY - maskShape.MinY ) / 40f;
			_markX = ( maskShape.MinX + maskShape.MaxX ) / 40f;
			_markY = ( maskShape.MinY + maskShape.MaxY ) / 40f;
			foreach ( var item in root.Items.Values )
			{
				if ( item.Depth <= mask.ClipDepth || item.Clip is not null || !movie.Shapes.TryGetValue( item.Character, out var shape ) ) continue;
				float wide = ( shape.MaxX - shape.MinX ) / 20f, high = ( shape.MaxY - shape.MinY ) / 20f;
				if ( wide > 40f || high > 40f ) continue;
				_markX = ( shape.MinX + shape.MaxX ) / 40f + item.Matrix.Tx / 20f;
				_markY = ( shape.MinY + shape.MaxY ) / 40f + item.Matrix.Ty / 20f;
				break;
			}
		}
		if ( _mapHalfHeight <= 0f ) _mapHalfHeight = 56f;

		// The compass strip: its letters stand a quarter turn apart, and the middle of its window is ahead.
		_compass = root.Find( "Compass" );
		var compassMask = _compass is null ? null : FindMaskOver( root, _compass.Depth );
		if ( _compass?.Clip is not null && compassMask is not null && movie.Shapes.TryGetValue( compassMask.Character, out var window ) )
		{
			_compassCentre = ( window.MinX + window.MaxX ) / 40f;
			float north = float.NaN, east = float.NaN;
			foreach ( var letter in _compass.Clip.Items.Values )
			{
				if ( !movie.Texts.TryGetValue( letter.Character, out var text ) ) continue;
				float middle = ( letter.Matrix.Tx + ( text.MinX + text.MaxX ) * 0.5f * letter.Matrix.A ) / 20f;
				if ( text.Text?.Contains( "@ui_N" ) == true && ( float.IsNaN( north ) || MathF.Abs( middle - 100f ) < MathF.Abs( north - 100f ) ) ) north = middle;
				if ( text.Text?.Contains( "@ui_E" ) == true && !float.IsNaN( north ) && middle > north && ( float.IsNaN( east ) || middle < east ) ) east = middle;
			}
			if ( !float.IsNaN( north ) && !float.IsNaN( east ) && east > north )
			{
				_compassFirstNorth = north;
				_compassPerDegree = ( east - north ) / 90f;
			}
			else _compass = null;
		}
		else _compass = null;

		// The back holds only what lies under the map, the front all the rest.
		var backRoot = _radarBack.Root.Find( "Root" )?.Clip;
		if ( backRoot is not null )
			foreach ( var item in backRoot.Items.Values ) item.Hidden = mask is null || item.Depth >= mask.Depth;
		if ( mask is not null )
			foreach ( var item in root.Items.Values ) if ( item.Depth < mask.Depth ) item.Hidden = true;
		_radarBack.Still = true;

		// The script hides every unit mark until the game hands it something to show, and holds the noise and the cone.
		var units = root.Find( "Units" )?.Clip;
		if ( units is not null ) foreach ( var item in units.Items.Values ) item.Hidden = true;
		root.Find( "Noise" )?.Clip?.Hold( 0 );
		root.Find( "HexIcons" )?.Clip?.GotoLabel( "normal", false );
		return true;
	}

	static MovieClip.Item FindMaskOver( MovieClip clip, int depth )
	{
		foreach ( var item in clip.Items.Values )
			if ( item.ClipDepth > 0 && item.Depth < depth && item.ClipDepth >= depth ) return item;
		return null;
	}

	/// <summary>Draw the radar with the wearer's surroundings in it. Called while the suit's readout is up.</summary>
	void DrawRadar( CameraComponent camera )
	{
		if ( !_player.IsValid() || !OpenRadar() ) return;

		float scale = Screen.Height / 768f;
		var onScreen = new Rect( 6f * scale + _hudJolt.x, RadarStage.Top * scale + _hudJolt.y, RadarStage.Width * scale, RadarStage.Height * scale );
		float opacity = 1f - _hudTear * 0.6f;

		// Where the wearer is and which way they look, in the game's own terms: metres, x to the east, y to the north.
		var level = FindLevel();
		var at = _player.WorldPosition;
		var ahead = _player.EyeAngles.WithPitch( 0f ).ToRotation().Forward;
		if ( level.IsValid() ) ahead = level.WorldRotation.Inverse * ahead;
		var place = level.IsValid() ? level.ToGame( at ) : new Vector2( -at.y, at.x ) / GameMount.Scale;
		var facing = new Vector2( -ahead.y, ahead.x ).Normal;
		float heading = ( MathF.Atan2( facing.x, facing.y ) * 180f / MathF.PI + 360f ) % 360f;

		var ground = GroundFor( level, place, camera );

		_radarBack.Draw( camera.Hud, RadarStage, onScreen, opacity );
		if ( ground is not null ) PaintMap( camera, ground, place, facing, onScreen, opacity );

		if ( _compass is not null )
		{
			float x = _compassCentre - ( _compassFirstNorth + heading * _compassPerDegree );
			_compass.Matrix.Tx = x * 20f;
			_radarFront.Touch();
		}
		_radarFront.Draw( camera.Hud, RadarStage, onScreen, opacity );
	}

	/// <summary>
	/// Lay the map under the radar's frame: for each pixel of the map's window, the spot of ground that lies there
	/// when ahead is up and the wearer stands on their mark.
	/// </summary>
	void PaintMap( CameraComponent camera, GroundPicture ground, Vector2 place, Vector2 facing, Rect onScreen, float opacity )
	{
		int width = Math.Clamp( (int)onScreen.Width, 16, 1024 ), height = Math.Clamp( (int)onScreen.Height, 16, 1024 );
		if ( _mapTexture is null || _mapWidth != width || _mapHeight != height )
		{
			_mapWidth = width;
			_mapHeight = height;
			_mapPixels = new byte[width * height * 4];
			_mapMask = MapMask( width, height );
			_mapTexture = Texture.Create( width, height, ImageFormat.RGBA8888 ).WithName( "crytek_radar_map" ).WithDynamicUsage().WithData( _mapPixels ).Finish();
		}

		if ( _sinceMapPaint > 1f / 30f )
		{
			_sinceMapPaint = 0f;
			float metresPerUnit = RadarRange / MathF.Max( _mapHalfHeight, 1f );
			var right = new Vector2( facing.y, -facing.x );
			float spanX = ground.East - ground.West, spanY = ground.North - ground.South;

			for ( int y = 0; y < height; y++ )
			{
				for ( int x = 0; x < width; x++ )
				{
					int i = y * width + x;
					byte cover = _mapMask[i];
					if ( cover == 0 ) { _mapPixels[i * 4 + 3] = 0; continue; }

					// The pixel on the movie's stage, then in the radar's own frame, then on the ground.
					float sx = ( RadarStage.Left + ( x + 0.5f ) / width * RadarStage.Width ) * 20f;
					float sy = ( RadarStage.Top + ( y + 0.5f ) / height * RadarStage.Height ) * 20f;
					float lx = ( _rootBack.A * sx + _rootBack.C * sy + _rootBack.Tx ) / 20f - _markX;
					float ly = ( _rootBack.B * sx + _rootBack.D * sy + _rootBack.Ty ) / 20f - _markY;
					var spot = place + facing * ( -ly * metresPerUnit ) + right * ( lx * metresPerUnit );

					float u = ( spot.x - ground.West ) / spanX;
					float v = ground.NorthUp ? ( ground.North - spot.y ) / spanY : ( spot.y - ground.South ) / spanY;
					if ( u < 0f || u >= 1f || v < 0f || v >= 1f )
					{
						_mapPixels[i * 4] = _mapPixels[i * 4 + 1] = _mapPixels[i * 4 + 2] = 0;
						_mapPixels[i * 4 + 3] = (byte)( cover * 0.6f );
						continue;
					}
					int px = Math.Min( (int)( u * ground.Width ), ground.Width - 1 ), py = Math.Min( (int)( v * ground.Height ), ground.Height - 1 );
					int k = ( py * ground.Width + px ) * 4;
					_mapPixels[i * 4] = ground.Rgba[k];
					_mapPixels[i * 4 + 1] = ground.Rgba[k + 1];
					_mapPixels[i * 4 + 2] = ground.Rgba[k + 2];
					_mapPixels[i * 4 + 3] = cover;
				}
			}
			_mapTexture.Update( _mapPixels, 0, 0, width, height );
		}

		camera.Hud.DrawTexture( _mapTexture, onScreen, Color.White.WithAlpha( opacity ) );
	}

	/// <summary>How much of each pixel of the radar the map shows through: the radar's own mask, painted on its own.</summary>
	byte[] MapMask( int width, int height )
	{
		var mask = new byte[width * height];
		var screen = MovieScreen.Open( RadarFile );
		var root = screen?.Root.Find( "Root" )?.Clip;
		var mapArea = root?.Find( "MapArea" );
		var shape = mapArea is null ? null : FindMaskOver( root, mapArea.Depth );
		if ( shape is null )
		{
			Array.Fill( mask, (byte)255 );
			return mask;
		}

		foreach ( var item in screen.Root.Items.Values ) item.Hidden = item.Clip != root;
		foreach ( var item in root.Items.Values ) item.Hidden = item != shape;
		shape.ClipDepth = 0;

		var raster = new MovieRaster( width, height ).For( screen.Movie );
		float sx = width / ( RadarStage.Width * 20f ), sy = height / ( RadarStage.Height * 20f );
		raster.Paint( screen.Root, new Affine { A = sx, D = sy, Tx = -RadarStage.Left * 20f * sx, Ty = -RadarStage.Top * 20f * sy } );
		for ( int i = 0; i < mask.Length; i++ ) mask[i] = raster.Pixels[i * 4 + 3];
		return mask;
	}

	LevelMark FindLevel()
	{
		if ( _level.IsValid() ) return _level;
		if ( _sinceLevelLook < 2f ) return null;
		_sinceLevelLook = 0f;
		_level = LevelMark.Find( Scene );
		return _level;
	}

	/// <summary>
	/// The ground to show: the level's own map seen from above, as its folder keeps it with the stretch of the world
	/// it covers. Where there is none (a level without one, or a map that isn't the game's), a picture taken from
	/// straight above the wearer stands in, taken again when they wander off it.
	/// </summary>
	GroundPicture GroundFor( LevelMark level, Vector2 place, CameraComponent camera )
	{
		string name = level.IsValid() ? level.Level : null;
		if ( name != _groundLevel )
		{
			_groundLevel = name;
			_ground = name is null ? null : LevelMap( name );
		}
		if ( _ground is not null && !_ground.Taken ) return _ground;

		// The picture taken from above reaches well past the radar's edge, so it is only taken again now and then.
		float reach = RadarRange * 2.2f;
		bool off = _ground is null || place.x - _ground.West < reach * 0.4f || _ground.East - place.x < reach * 0.4f
			|| place.y - _ground.South < reach * 0.4f || _ground.North - place.y < reach * 0.4f;
		if ( off && _sinceSnapshot > 0.5f )
		{
			_sinceSnapshot = 0f;
			_ground = SkyPicture( level, place, reach, camera ) ?? _ground;
		}
		return _ground;
	}

	static GroundPicture LevelMap( string level )
	{
		var mount = GameMount.Current;
		var xml = mount?.ReadLooseText( $"Game/Levels/{level}/{level}.xml" );
		if ( xml is null ) return null;

		var m = Regex.Match( xml, @"<MiniMap\s([^>]*)" );
		if ( !m.Success ) return null;
		string Get( string key ) => Regex.Match( m.Groups[1].Value, key + @"=""([^""]*)""" ).Groups[1].Value;
		float Number( string key ) => float.TryParse( Get( key ), NumberStyles.Float, CultureInfo.InvariantCulture, out var n ) ? n : 0f;

		float west = Number( "startX" ), south = Number( "startY" ), east = Number( "endX" ), north = Number( "endY" );
		// Some levels name a map that covers no ground at all (0 to 1): they have none to show.
		if ( east - west < 16f || north - south < 16f ) return null;

		var rgba = mount.ReadLevelPicture( level, Get( "Filename" ), 2048, out int width, out int height );
		if ( rgba is null || width <= 0 || height <= 0 ) return null;
		return new GroundPicture { Rgba = rgba, Width = width, Height = height, West = west, East = east, South = south, North = north, NorthUp = false };
	}

	/// <summary>Take a picture of the ground from straight above <paramref name="place"/>, north up, reaching <paramref name="reach"/> metres each way.</summary>
	GroundPicture SkyPicture( LevelMark level, Vector2 place, float reach, CameraComponent camera )
	{
		const int Size = 512;
		try
		{
			if ( !_skyCamera.IsValid() )
			{
				_skyCamera = new GameObject( false, "Suit radar camera" );
				_skyCamera.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
				var lens = _skyCamera.AddComponent<CameraComponent>();
				lens.IsMainCamera = false;
				lens.Orthographic = true;
				lens.ZNear = 1f;
				lens.ZFar = 20000f;
			}

			var view = _skyCamera.Components.Get<CameraComponent>( FindMode.EverythingInSelf );
			view.OrthographicHeight = reach * 2f * GameMount.Scale;
			view.BackgroundColor = Color.Black;
			view.RenderExcludeTags.Add( "player" );
			view.RenderExcludeTags.Add( "viewmodel" );

			// Straight down, with the top of the picture to the north (the scene's forward).
			// Not far above: from high up the scene's haze would hide the ground. What stands taller is cut off at the top.
			float high = _player.WorldPosition.z + 3000f;
			var over = level.IsValid() ? level.ToScene( place, high ) : new Vector3( place.y, -place.x, 0f ) * GameMount.Scale + Vector3.Up * high;
			_skyCamera.WorldPosition = over;
			_skyCamera.WorldRotation = Rotation.From( 90f, level.IsValid() ? level.WorldRotation.Yaw() : 0f, 0f );

			// The picture is of the ground, not the air: the scene's haze is put aside while it is taken.
			var hazes = new System.Collections.Generic.List<Component>();
			foreach ( var part in Scene.GetAllComponents<Component>() )
				if ( part.Enabled && part.GetType().Name.Contains( "Fog" ) ) hazes.Add( part );
			foreach ( var haze in hazes ) haze.Enabled = false;
			var picture = new Bitmap( Size, Size, false );
			try { view.RenderToBitmap( picture ); }
			finally { foreach ( var haze in hazes ) haze.Enabled = true; }
			var colours = picture.GetPixels32();
			if ( colours is null || colours.Length < Size * Size ) return null;

			var rgba = new byte[Size * Size * 4];
			for ( int i = 0; i < Size * Size; i++ )
			{
				rgba[i * 4] = colours[i].r;
				rgba[i * 4 + 1] = colours[i].g;
				rgba[i * 4 + 2] = colours[i].b;
				rgba[i * 4 + 3] = 255;
			}
			return new GroundPicture { Rgba = rgba, Width = Size, Height = Size, West = place.x - reach, East = place.x + reach, South = place.y - reach, North = place.y + reach, Taken = true };
		}
		catch ( Exception e )
		{
			Log.Warning( $"Crysis: couldn't take the radar's picture from above: {e.Message}" );
			return null;
		}
	}

	void ClearRadar()
	{
		if ( _skyCamera.IsValid() ) _skyCamera.Destroy();
		_skyCamera = null;
	}
}
