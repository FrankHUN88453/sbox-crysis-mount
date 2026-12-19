using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CrysisMount.Formats;
using Sandbox;
using Sandbox.Mounting;

namespace CrysisMount;

/// <summary>
/// Mounts an installed copy of Crysis Remastered: its models, textures and sounds are read straight
/// out of the game's own pak files, nothing is shipped with the mount.
/// </summary>
public sealed class GameMount : BaseGameMount
{
	public const long AppId = 1715130;

	/// <summary>
	/// CryEngine works in metres, the scene in inches.
	/// </summary>
	public const float Scale = 39.37f;

	/// <summary>
	/// What this game is called in asset paths. The assembly can hold mounts for more than one of the studio's
	/// games, so each goes by its own name.
	/// </summary>
	public const string MountIdent = "crysisremastered";

	public override string Ident => MountIdent;
	public override string Title => "Crysis Remastered";
	public override long? SteamAppId => AppId;

	[ConVar( "crysis_texture_size", Help = "Largest texture size the Crysis mount loads, in pixels." )]
	public static int TextureSize { get; set; } = 1024;

	BaseFileSystem _fileSystem;
	readonly List<PakFile> _paks = new();
	readonly Dictionary<string, PakFile.Entry> _files = new( StringComparer.Ordinal );
	readonly ConcurrentDictionary<string, Texture> _textures = new();
	readonly ConcurrentDictionary<string, Material> _materials = new();
	readonly ConcurrentDictionary<string, XmlNode> _materialFiles = new();
	readonly ConcurrentDictionary<string, SoundBank> _banks = new();
	readonly object _createLock = new();
	Material _fallback;

	public static GameMount Current
	{
		get => _current ?? (_current = Sandbox.Mounting.Directory.Get( MountIdent ) as GameMount);
		private set => _current = value;
	}
	static GameMount _current;

	/// <summary>
	/// A sample bank's header, read once.
	/// </summary>
	public sealed class SoundBank
	{
		public PakFile.Entry Entry;
		public FsbFile File;
		public string Folder;
	}

	protected override void Initialize( InitializeContext context )
	{
		if ( !context.IsAppInstalled( AppId ) ) return;

		_fileSystem = context.GetFileSystem( AppId );
		IsInstalled = _fileSystem is not null && _fileSystem.FileExists( "/Game/objects.pak" );
	}

	/// <summary>The game's archives under Game/.</summary>
	static readonly string[] PakNames = { "objects", "objectsch", "objectslb", "objectslba1", "objectslba2", "objectsw", "textures", "texturestr1", "texturestr2", "gamedata", "scripts", "sounds", "music", "animations" };

	protected override Task Mount( MountContext context )
	{
		if ( _fileSystem is null ) return Task.CompletedTask;

		Current = this;

		foreach ( var name in PakNames )
		{
			string path = $"/Game/{name}.pak";
			if ( !_fileSystem.FileExists( path ) ) continue;

			try
			{
				var pak = new PakFile( name, _fileSystem.OpenRead( path, FileMode.Open ) );
				_paks.Add( pak );
				foreach ( var entry in pak.Entries ) _files[entry.Name] = entry;
			}
			catch ( Exception e )
			{
				context.AddError( $"Couldn't open {path}: {e.Message}" );
			}
		}

		// Spoken lines are kept apart, one archive a language; whichever the install has is used.
		try
		{
			foreach ( var archive in _fileSystem.FindFile( "/Game/Localized", "*.pak" ) )
			{
				var pak = new PakFile( archive, _fileSystem.OpenRead( $"/Game/Localized/{archive}", FileMode.Open ) );
				_paks.Add( pak );
				foreach ( var entry in pak.Entries )
					if ( ( entry.Name.EndsWith( ".fsb" ) || entry.Name.EndsWith( ".mp2" ) ) && !_files.ContainsKey( entry.Name ) ) _files[entry.Name] = entry;
				break;
			}
		}
		catch ( Exception e )
		{
			context.AddError( $"Couldn't open the spoken lines: {e.Message}" );
		}

		OpenEnginePictures();
		OpenTexts();

		if ( _files.Count == 0 ) return Task.CompletedTask;

		// Each level brings a few models of its own, the pieces its buildings were cut from.
		try
		{
			foreach ( var level in LevelNames().ToList() )
			{
				var pak = OpenLevel( level );
				_paks.Add( pak );
				foreach ( var entry in pak.Entries )
					if ( entry.Name.StartsWith( "brush/" ) && entry.Name.EndsWith( ".cgf" ) )
						_files[$"levels/{level.ToLowerInvariant()}/{entry.Name}"] = entry;
			}
		}
		catch ( Exception e )
		{
			context.AddError( $"Couldn't open the levels: {e.Message}" );
		}

		var used = new HashSet<string>( StringComparer.Ordinal );
		int models = 0, textures = 0, sounds = 0;

		foreach ( var (listed, entry) in _files )
		{
			// A level's own files are listed under the level's folder, not under the name its archive gives them.
			string name = listed;

			if ( name.EndsWith( ".cgf" ) || name.EndsWith( ".cga" ) || name.EndsWith( ".chr" ) )
			{
				// Lower detail copies of a model would only clutter the list.
				if ( IsLod( name ) ) continue;

				string path = ModelPath( name );
				if ( !used.Add( path ) ) continue;
				context.Add( ResourceType.Model, path, new ModelLoader( name ) );
				models++;
			}
			else if ( name.EndsWith( ".cdf" ) && Characters.CharacterDefinition.Usable( this, name ) )
			{
				// A character put together from its parts.
				string path = Characters.CharacterLoader.ModelPath( name );
				if ( !used.Add( path ) ) continue;
				context.Add( ResourceType.Model, path, new Characters.CharacterLoader( name ) );
				models++;

				// A first person body: what of it is seen from the eye, on its own as well.
				if ( name.EndsWith( "_fp3p.cdf" ) )
				{
					string part = Characters.CharacterLoader.ModelPath( name, Characters.CharacterLoader.FirstPersonPart );
					if ( used.Add( part ) ) context.Add( ResourceType.Model, part, new Characters.CharacterLoader( name, Characters.CharacterLoader.FirstPersonPart ) );
				}
			}
			else if ( name.EndsWith( ".dds" ) || name.EndsWith( ".dds.0" ) )
			{
				string dds = name.EndsWith( ".0" ) ? name[..^2] : name;
				string path = dds[..^4] + ".vtex";
				if ( !used.Add( path ) ) continue;
				context.Add( ResourceType.Texture, path, new TextureLoader( dds ) );
				textures++;
			}
			else if ( name.EndsWith( ".ogg" ) )
			{
				string path = name[..^4] + ".vsnd";
				if ( !used.Add( path ) ) continue;
				context.Add( ResourceType.Sound, path, new MusicLoader( name ) );
				sounds++;
			}
			else if ( name.EndsWith( ".mp2" ) )
			{
				// Spoken lines, one file a line.
				string path = name[..^4] + ".vsnd";
				if ( !used.Add( path ) ) continue;
				context.Add( ResourceType.Sound, path, new SpokenLoader( name ) );
				sounds++;
			}
			else if ( name.EndsWith( ".fsb" ) )
			{
				sounds += AddBank( context, entry, used );
			}
		}

		int weapons = Weapons.WeaponPrefab.AddAll( this, context );
		Suit.SuitPrefab.Add( context );
		int supplies = Items.SupplyPrefab.AddAll( this, context );
		int vehicles = Vehicles.VehiclePrefab.AddAll( this, context );
		int props = Levels.PropPrefab.AddAll( this, context );
		int levels = Levels.LevelPrefab.AddAll( this, context );
		Levels.LevelScene.AddAll( this, context );
		int npcs = Characters.NpcPrefab.AddAll( this, context );

		Log.Info( $"Crysis: {models} models, {textures} textures, {sounds} sounds, {weapons} weapons, {supplies} supplies, {vehicles} vehicles, {props} props, {levels} levels, {npcs} characters" );
		IsMounted = true;
		return Task.CompletedTask;
	}

	int AddBank( MountContext context, PakFile.Entry entry, HashSet<string> used )
	{
		try
		{
			var first = entry.ReadRange( 0, 24 );
			int headerLength = FsbFile.HeaderLength( first );
			if ( headerLength <= 0 ) return 0;

			var file = FsbFile.Read( entry.ReadRange( 0, headerLength ) );
			if ( file is null ) return 0;

			string folder = entry.Name[..^4];
			var bank = new SoundBank { Entry = entry, File = file, Folder = folder };
			_banks[folder] = bank;

			int added = 0;
			foreach ( var sample in file.Samples )
			{
				if ( sample.Codec == FsbFile.Codec.Unknown ) continue;
				string path = $"{folder}/{PakFile.Normalize( sample.Name )}.vsnd";
				if ( !used.Add( path ) ) continue;
				context.Add( ResourceType.Sound, path, new SoundLoader( bank, sample ) );
				added++;
			}

			return added;
		}
		catch ( Exception e )
		{
			Log.Warning( $"Crysis: couldn't read sample bank {entry.Name}: {e.Message}" );
			return 0;
		}
	}

	protected override void Shutdown()
	{
		foreach ( var pak in _paks ) pak.Dispose();
		_paks.Clear();
		_files.Clear();
		_textures.Clear();
		_materials.Clear();
		_materialFiles.Clear();
		_banks.Clear();
		_projects.Clear();
		_eventFiles.Clear();
		_eventSamples.Clear();
		_fallback = null;
		_cloak = _cloakScreen = null;
		_flatNormal = _rough = _black = null;
		if ( Current == this ) Current = null;
	}

	static bool IsLod( string name )
	{
		int at = name.LastIndexOf( "_lod", StringComparison.Ordinal );
		return at > 0 && at + 5 < name.Length && char.IsDigit( name[at + 4] ) && name[at + 5] == '.';
	}

	/// <summary>
	/// The mount relative path a game model is listed at.
	/// </summary>
	public static string ModelPath( string gameFile )
	{
		gameFile = PakFile.Normalize( gameFile );
		// A few objects exist as both a static and a character file, so keep the kind in the name for those.
		return gameFile.EndsWith( ".cgf" ) ? gameFile[..^4] + ".vmdl" : gameFile + ".vmdl";
	}

	public string AssetPath( string relative ) => $"mount://{Ident}/{relative}";

	public bool FileExists( string name ) => _files.ContainsKey( PakFile.Normalize( name ) );

	public byte[] ReadFile( string name )
	{
		if ( _files.Count == 0 && _fileSystem is not null ) ReopenPaks();
		return _files.TryGetValue( PakFile.Normalize( name ), out var entry ) ? entry.Read() : null;
	}

	/// <summary>
	/// A file the game keeps loose in its install rather than in an archive, such as its settings files
	/// (Engine/Config/common.cfg). Null when there is none.
	/// </summary>
	public string ReadLooseText( string path )
	{
		if ( _fileSystem is null ) return null;
		path = "/" + path.Replace( '\\', '/' ).TrimStart( '/' );
		try
		{
			if ( !_fileSystem.FileExists( path ) ) return null;
			using var stream = _fileSystem.OpenRead( path, FileMode.Open );
			using var reader = new StreamReader( stream );
			return reader.ReadToEnd();
		}
		catch
		{
			return null;
		}
	}

	/// <summary>The game's tables of words shown on screen, in English: only those, whatever language the spoken lines are in.</summary>
	void OpenTexts()
	{
		const string path = "/Game/Localized/english.pak";
		if ( !_fileSystem.FileExists( path ) ) return;
		try
		{
			var pak = new PakFile( "english", _fileSystem.OpenRead( path, FileMode.Open ) );
			_paks.Add( pak );
			foreach ( var entry in pak.Entries )
				if ( entry.Name.StartsWith( "languages/" ) ) _files[entry.Name] = entry;
		}
		catch { }
	}

	void ReopenPaks()
	{
		foreach ( var pak in _paks ) pak.Dispose();
		_paks.Clear();
		_files.Clear();

		foreach ( var n in PakNames )
		{
			string path = $"/Game/{n}.pak";
			if ( !_fileSystem.FileExists( path ) ) continue;
			try
			{
				var pak = new PakFile( n, _fileSystem.OpenRead( path, FileMode.Open ) );
				_paks.Add( pak );
				foreach ( var entry in pak.Entries ) _files[entry.Name] = entry;
			}
			catch { }
		}

		OpenEnginePictures();
		OpenTexts();
	}

	/// <summary>The engine's own pictures under Engine/: the suit's weave of cells, its noise and its palettes.</summary>
	void OpenEnginePictures()
	{
		const string path = "/Engine/engine.pak";
		if ( !_fileSystem.FileExists( path ) ) return;
		try
		{
			var pak = new PakFile( "engine", _fileSystem.OpenRead( path, FileMode.Open ) );
			_paks.Add( pak );
			foreach ( var entry in pak.Entries )
				if ( entry.Name.StartsWith( "shaders/engineassets/" ) && !_files.ContainsKey( entry.Name ) ) _files[entry.Name] = entry;
		}
		catch ( Exception e )
		{
			Log.Warning( $"Crysis: couldn't open the engine's pictures: {e.Message}" );
		}
	}

	/// <summary>Every file of a kind with these words somewhere in its path, wherever it lies.</summary>
	public IEnumerable<string> FilesNamed( string words, string extension )
	{
		foreach ( var name in _files.Keys )
			if ( name.EndsWith( extension, StringComparison.Ordinal ) && name.Contains( words, StringComparison.OrdinalIgnoreCase ) ) yield return name;
	}

	public IEnumerable<string> FilesIn( string folder, string extension )
	{
		folder = PakFile.Normalize( folder ).TrimEnd( '/' ) + "/";
		foreach ( var name in _files.Keys )
		{
			if ( !name.StartsWith( folder, StringComparison.Ordinal ) || !name.EndsWith( extension, StringComparison.Ordinal ) ) continue;
			if ( name.IndexOf( '/', folder.Length ) >= 0 ) continue;
			yield return name;
		}
	}

	public SoundBank FindBank( string folder ) => _banks.TryGetValue( PakFile.Normalize( folder ), out var bank ) ? bank : null;

	readonly ConcurrentDictionary<string, string> _eventSamples = new( StringComparer.OrdinalIgnoreCase );
	readonly ConcurrentDictionary<string, FevFile> _projects = new( StringComparer.OrdinalIgnoreCase );
	readonly ConcurrentDictionary<string, string[]> _eventFiles = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>
	/// Every recording a sound event of the game may play ("Sounds/l_island:amb_natural_animals:ambience_at_the_first_camp"),
	/// as mount paths, read from the event project of its folder (sounds/l_island/l_island.fev). Empty when the game
	/// plays nothing for it (its placeholder of silence); null when the project or the event can't be found.
	/// </summary>
	public string[] EventSamples( string soundEvent )
	{
		if ( string.IsNullOrWhiteSpace( soundEvent ) ) return null;
		var parts = soundEvent.Trim().Replace( '\\', '/' ).ToLowerInvariant().Split( ':' );
		if ( parts.Length < 2 ) return null;
		string project = parts[0].TrimEnd( '/' );
		project = project[( project.LastIndexOf( '/' ) + 1 )..];
		if ( project.Length == 0 ) return null;
		string path = string.Join( ":", parts.Skip( 1 ) );

		return _eventFiles.GetOrAdd( project + ":" + path, _ =>
		{
			var own = Played( project, path );
			if ( own is not null ) return own;

			// The remastered game moved some events to other folders' projects (the tank level's random birds now live
			// with the village's): the same group and event elsewhere, one that plays something before one that doesn't.
			string[] silent = null;
			foreach ( var other in Projects() )
			{
				if ( other == project ) continue;
				var there = Played( other, path );
				if ( there is null ) continue;
				if ( there.Length > 0 ) return there;
				silent ??= there;
			}
			if ( silent is not null ) return silent;

			// Last, an event of the same name in another group ("amb_natural:ambience_beach_2" became
			// "amb_natural_no_battle:ambience_beach_2").
			string name = ":" + parts[^1];
			foreach ( var other in Projects() )
			{
				var file = _projects.GetOrAdd( other, n => FevFile.Read( ReadFile( $"sounds/{n}/{n}.fev" ) ) );
				if ( file is null ) continue;
				foreach ( var key in file.Events.Keys )
				{
					if ( !key.EndsWith( name, StringComparison.OrdinalIgnoreCase ) ) continue;
					var there = Played( other, key );
					if ( there is { Length: > 0 } ) return there;
				}
			}
			return null;
		} );
	}

	/// <summary>The folders under sounds that hold an event project, in a fixed order.</summary>
	IEnumerable<string> Projects()
	{
		return _files.Keys
			.Where( k => k.StartsWith( "sounds/" ) && k.EndsWith( ".fev" ) )
			.Select( k => k.Split( '/' ) )
			.Where( p => p.Length == 3 && p[2] == p[1] + ".fev" )
			.Select( p => p[1] )
			.OrderBy( p => p, StringComparer.Ordinal );
	}

	/// <summary>What an event of one project plays, as <see cref="EventSamples"/> says; null when it isn't there.</summary>
	string[] Played( string project, string path )
	{
		var file = _projects.GetOrAdd( project, name => FevFile.Read( ReadFile( $"sounds/{name}/{name}.fev" ) ) );
		if ( file is null || !file.Events.TryGetValue( path, out var waves ) ) return null;

		var found = new List<string>();
		foreach ( var wave in waves )
		{
			// The game's stand-in for "nothing here".
			if ( wave.Name.Contains( "blank", StringComparison.OrdinalIgnoreCase ) ) continue;
			var bank = FindBank( $"sounds/{project}/{wave.Bank}" );
			if ( bank is null || wave.Index < 0 || wave.Index >= bank.File.Samples.Count ) continue;
			var sample = bank.File.Samples[wave.Index];
			if ( sample.Codec == FsbFile.Codec.Unknown ) continue;
			string asset = AssetPath( $"{bank.Folder}/{PakFile.Normalize( sample.Name )}.vsnd" );
			if ( !found.Contains( asset ) ) found.Add( asset );
		}
		return found.ToArray();
	}

	/// <summary>
	/// The recording a sound event of the game plays ("Sounds/environment:doors:door_wood_1_open"), as a mount path,
	/// or null. Events and their recordings share a name, give or take the number in it: a recording of the
	/// same name is taken first, then one that differs only in its numbers.
	/// </summary>
	public string EventSample( string soundEvent )
	{
		if ( string.IsNullOrWhiteSpace( soundEvent ) ) return null;

		// The game's own event project says exactly; only where it can't be read is the name gone by.
		var played = EventSamples( soundEvent );
		if ( played is not null ) return played.Length > 0 ? played[0] : null;

		string name = soundEvent.Split( ':' ).Last().Trim().ToLowerInvariant();
		if ( name.Length == 0 ) return null;

		return _eventSamples.GetOrAdd( name, key =>
		{
			static string Bare( string x ) => System.Text.RegularExpressions.Regex.Replace( x, @"[\d_]+", "" );
			string bare = Bare( key ), near = null;
			foreach ( var bank in _banks.Values )
			{
				foreach ( var sample in bank.File.Samples )
				{
					if ( sample.Codec == FsbFile.Codec.Unknown ) continue;
					string sampleName = PakFile.Normalize( sample.Name );
					string path = $"{bank.Folder}/{sampleName}.vsnd";
					if ( sampleName == key ) return AssetPath( path );
					if ( near is null && Bare( sampleName ) == bare ) near = AssetPath( path );
				}
			}
			return near;
		} );
	}

	/// <summary>
	/// Load one of the game's textures. <paramref name="dds"/> is the game path ending in .dds.
	/// Returns null when the file isn't there or isn't a format this mount decodes.
	/// </summary>
	public Texture LoadTexture( string dds, bool normalMap )
	{
		dds = PakFile.Normalize( dds );
		string key = normalMap ? dds + "#n" : dds;
		if ( _textures.TryGetValue( key, out var cached ) ) return cached;

		Texture texture = null;
		try
		{
			texture = DecodeTexture( dds, normalMap, key );
		}
		catch ( Exception e )
		{
			Log.Warning( $"Crysis: couldn't decode {dds}: {e.Message}" );
		}

		_textures[key] = texture;
		return texture;
	}

	Texture DecodeTexture( string dds, bool normalMap, string name )
	{
		var rgba = DecodePixels( dds, normalMap, out int width, out int height );
		if ( rgba is null ) return null;

		lock ( _createLock )
		{
			return Texture.Create( width, height, ImageFormat.RGBA8888 )
				.WithName( AssetPath( name ) )
				.WithData( rgba )
				.WithMips()
				.Finish();
		}
	}

	readonly ConcurrentDictionary<string, Texture[]> _tiles = new();

	/// <summary>
	/// One of the game's sprite sheets cut into its tiles, row by row. <paramref name="reference"/> is the
	/// image as an effect or material names it. Null when it can't be read.
	/// </summary>
	public Texture[] LoadTiles( string reference, int across, int down )
	{
		string dds = ResolveTexture( reference );
		if ( dds is null ) return null;

		across = Math.Clamp( across, 1, 16 );
		down = Math.Clamp( down, 1, 16 );
		string key = $"{dds}#{across}x{down}";
		if ( _tiles.TryGetValue( key, out var cached ) ) return cached;

		Texture[] tiles = null;
		try
		{
			var rgba = DecodePixels( dds, false, out int width, out int height );
			int tileWidth = width / across, tileHeight = height / down;
			if ( rgba is not null && tileWidth > 0 && tileHeight > 0 )
			{
				tiles = new Texture[across * down];
				for ( int i = 0; i < tiles.Length; i++ )
				{
					int left = i % across * tileWidth, top = i / across * tileHeight;
					var pixels = new byte[tileWidth * tileHeight * 4];
					for ( int y = 0; y < tileHeight; y++ )
						Buffer.BlockCopy( rgba, ( ( top + y ) * width + left ) * 4, pixels, y * tileWidth * 4, tileWidth * 4 );

					lock ( _createLock )
					{
						tiles[i] = Texture.Create( tileWidth, tileHeight, ImageFormat.RGBA8888 )
							.WithName( AssetPath( $"{key}/{i}" ) )
							.WithData( pixels )
							.WithMips()
							.Finish();
					}
				}
			}
		}
		catch ( Exception e )
		{
			Log.Warning( $"Crysis: couldn't cut {dds} into tiles: {e.Message}" );
		}

		_tiles[key] = tiles;
		return tiles;
	}

	readonly ConcurrentDictionary<string, Effects.EffectLibrary> _effects = new();

	/// <summary>
	/// One of the game's particle effects by the name its scripts use, such as "library.group.effect".
	/// </summary>
	public Effects.EffectLayer FindEffect( string name )
	{
		if ( string.IsNullOrWhiteSpace( name ) ) return null;

		int dot = name.IndexOf( '.' );
		if ( dot <= 0 ) return null;

		var library = _effects.GetOrAdd( name[..dot].ToLowerInvariant(), key =>
		{
			try
			{
				var data = ReadFile( $"libs/particles/{key}.xml" );
				return data is null ? null : new Effects.EffectLibrary( XmlNode.Parse( data ) );
			}
			catch ( Exception e )
			{
				Log.Warning( $"Crysis: couldn't read the {key} effects: {e.Message}" );
				return null;
			}
		} );

		return library?.Find( name[( dot + 1 )..] );
	}

	/// <summary>The colours of one of the game's pictures (a .dds file, whole or split), four bytes a pixel. Null when there is none.</summary>
	public byte[] ReadPicture( string dds, out int width, out int height )
	{
		width = height = 0;
		try { return DecodePixels( PakFile.Normalize( dds ), false, out width, out height ); }
		catch ( Exception e )
		{
			Log.Warning( $"Crysis: couldn't decode {dds}: {e.Message}" );
			return null;
		}
	}

	byte[] DecodePixels( string dds, bool normalMap, out int width, out int height, int largest = 0, Func<string, byte[]> read = null, Func<string, bool> has = null )
	{
		width = height = 0;
		read ??= name => _files.TryGetValue( name, out var entry ) ? entry.Read() : null;
		has ??= _files.ContainsKey;

		byte[] header;
		int split = 0;
		if ( has( dds + ".0" ) )
		{
			header = read( dds + ".0" );
			while ( has( $"{dds}.{split + 1}" ) ) split++;
		}
		else if ( has( dds ) )
		{
			header = read( dds );
		}
		else
		{
			return null;
		}

		var image = DdsFile.ReadHeader( header );
		if ( image is null || image.IsCube || image.Format == DdsFile.Layout.Unknown ) return null;

		int mip = image.PickMip( Math.Clamp( largest > 0 ? largest : TextureSize, 64, 8192 ) );
		var data = image.ReadMip( mip, split, i => read( $"{dds}.{i}" ), out int offset );
		if ( data is null ) return null;

		width = image.MipWidth( mip );
		height = image.MipHeight( mip );
		return image.Decode( data, offset, mip, normalMap );
	}

	/// <summary>
	/// Resolve a texture reference from a material file, which names the source image rather than the shipped one.
	/// </summary>
	string ResolveTexture( string reference )
	{
		if ( string.IsNullOrWhiteSpace( reference ) ) return null;

		// A picture that plays as a run of numbered frames is named by its first and last number and its pace,
		// as in "beam_##00_03(0.05)"; the first frame stands for the run.
		int run = reference.IndexOf( "##", StringComparison.Ordinal );
		if ( run >= 0 )
		{
			int end = run + 2;
			while ( end < reference.Length && char.IsDigit( reference[end] ) ) end++;
			string firstFrame = reference[( run + 2 )..end];
			int rest = end;
			if ( rest < reference.Length && reference[rest] == '_' )
			{
				rest++;
				while ( rest < reference.Length && char.IsDigit( reference[rest] ) ) rest++;
			}

			if ( rest < reference.Length && reference[rest] == '(' )
			{
				int close = reference.IndexOf( ')', rest );
				if ( close > rest ) rest = close + 1;
			}

			reference = reference[..run] + firstFrame + reference[rest..];
		}

		string name = PakFile.Normalize( reference );
		int dot = name.LastIndexOf( '.' );
		if ( dot > name.LastIndexOf( '/' ) ) name = name[..dot];
		name += ".dds";
		return _files.ContainsKey( name ) || _files.ContainsKey( name + ".0" ) ? name : null;
	}

	/// <summary>
	/// The pictures and colour of one of the game's decal materials ("materials/decals/metal_tin"), or null
	/// when it isn't there or has no picture.
	/// </summary>
	public (Texture Color, Texture Normal, Color Tint)? LoadDecal( string material )
	{
		string mtl = PakFile.Normalize( material );
		if ( !mtl.EndsWith( ".mtl" ) ) mtl += ".mtl";
		var node = MaterialFile( mtl );
		if ( node is null ) return null;
		// A decal material with sub materials draws with its first.
		if ( node.Child( "SubMaterials" ) is { Children.Count: > 0 } subs ) node = subs.Children[0];

		Texture color = null, normal = null;
		foreach ( var texture in node.Child( "Textures" )?.Children ?? new List<XmlNode>() )
		{
			string file = ResolveTexture( texture.Get( "File", "" ) );
			if ( file is null ) continue;
			switch ( texture.Get( "Map", "" ) )
			{
				case "Diffuse": color = LoadTexture( file, false ); break;
				case "Bumpmap": normal = LoadTexture( file, true ); break;
			}
		}
		if ( color is null ) return null;

		var tint = ParseColor( node.Get( "Diffuse" ) );
		return (color, normal, tint.WithAlpha( Math.Clamp( node.GetFloat( "Opacity", 1f ), 0f, 1f ) ));
	}

	/// <summary>
	/// The picture a material draws with and its colour and opacity, for materials drawn by hand here (clouds):
	/// the material path as a level names it, with or without ".mtl". Null when it can't be read.
	/// </summary>
	public (string Picture, Color Tint)? MaterialPicture( string material )
	{
		if ( string.IsNullOrWhiteSpace( material ) ) return null;
		string mtl = PakFile.Normalize( material );
		if ( !mtl.EndsWith( ".mtl" ) ) mtl += ".mtl";
		var root = MaterialFile( mtl );
		if ( root is null ) return null;

		var node = root.Child( "SubMaterials" )?.Children.FirstOrDefault() ?? root;
		string picture = node.Child( "Textures" )?.ChildrenNamed( "Texture" ).FirstOrDefault( x => x.Get( "Map", "" ) == "Diffuse" )?.Get( "File" );
		if ( string.IsNullOrEmpty( picture ) ) return null;
		var tint = ParseColor( node.Get( "Diffuse" ) );
		return (picture, tint.WithAlpha( Math.Clamp( node.GetFloat( "Opacity", 1f ), 0f, 1f ) ));
	}

	XmlNode MaterialFile( string mtl ) => MaterialFile( mtl, 0 );

	XmlNode MaterialFile( string mtl, int depth )
	{
		return _materialFiles.GetOrAdd( mtl, path =>
		{
			var data = ReadFile( path );
			var root = data is null ? null : XmlNode.Parse( data );

			// A part can borrow a material kept in a library of its own (<MaterialRef Name="Materials/alien_level_material/rib_07"/>):
			// the alien ship's walls and machines are nearly all made that way. The borrowed material takes the part's place.
			var subs = root?.Child( "SubMaterials" );
			if ( subs is not null && depth < 4 )
			{
				for ( int i = 0; i < subs.Children.Count; i++ )
				{
					var part = subs.Children[i];
					if ( !part.Name.Equals( "MaterialRef", StringComparison.OrdinalIgnoreCase ) ) continue;
					string name = PakFile.Normalize( part.Get( "Name", "" ) );
					if ( name.Length == 0 ) continue;
					if ( !name.EndsWith( ".mtl" ) ) name += ".mtl";
					if ( name == path ) continue;
					var borrowed = MaterialFile( name, depth + 1 );
					if ( borrowed is null ) continue;
					subs.Children[i] = borrowed.Child( "SubMaterials" )?.Children.FirstOrDefault() ?? borrowed;
				}
			}
			return root;
		} );
	}

	/// <summary>
	/// The material a model's subset draws with, or null when that sub material is one the game never draws.
	/// </summary>
	public Material LoadMaterial( string modelFile, string materialName, int subMaterial )
	{
		string mtl = FindMaterialFile( modelFile, materialName );
		if ( mtl is null ) return Fallback;

		string key = $"{mtl}#{subMaterial}";
		if ( _materials.TryGetValue( key, out var cached ) ) return cached;

		Material material = Fallback;
		try
		{
			var root = MaterialFile( mtl );
			var node = root;
			var subs = root?.Child( "SubMaterials" );
			// A part numbered past the end of the material's list is drawn by the game with its stand-in material,
			// not with the last one listed, which is often a collision stand-in.
			if ( subs is not null && subs.Children.Count > 0 )
				node = subMaterial < subs.Children.Count ? subs.Children[Math.Max( subMaterial, 0 )] : null;

			if ( node is not null ) material = CreateMaterial( node, key );
		}
		catch ( Exception e )
		{
			Log.Warning( $"Crysis: couldn't build material {key}: {e.Message}" );
		}

		_materials[key] = material;
		return material;
	}

	readonly ConcurrentDictionary<string, bool> _vertexTinted = new();

	/// <summary>Whether a sub material says its colour is shaded by the colours kept at each vertex of the model.</summary>
	public bool TintedByVertex( string modelFile, string materialName, int subMaterial )
	{
		string mtl = FindMaterialFile( modelFile, materialName );
		if ( mtl is null ) return false;

		return _vertexTinted.GetOrAdd( $"{mtl}#{subMaterial}", _ =>
		{
			try
			{
				var root = MaterialFile( mtl );
				var node = root;
				var subs = root?.Child( "SubMaterials" );
				if ( subs is not null && subs.Children.Count > 0 )
					node = subs.Children[Math.Clamp( subMaterial, 0, subs.Children.Count - 1 )];
				return node?.Get( "StringGenMask", "" ).Contains( "%VERTCOLORS", StringComparison.OrdinalIgnoreCase ) == true;
			}
			catch ( Exception )
			{
				return false;
			}
		} );
	}

	readonly ConcurrentDictionary<string, bool> _vertexBent = new();

	/// <summary>Whether a sub material is a plant's whose bending, or shade between its leaves, is kept in the colours at each vertex.</summary>
	public bool BentByVertex( string modelFile, string materialName, int subMaterial )
	{
		if ( !UseOwnShader || !PlantsOnOwnShader ) return false;
		string mtl = FindMaterialFile( modelFile, materialName );
		if ( mtl is null ) return false;

		return _vertexBent.GetOrAdd( $"{mtl}#{subMaterial}", _ =>
		{
			try
			{
				var node = MaterialFile( mtl );
				var subs = node?.Child( "SubMaterials" );
				if ( subs is not null && subs.Children.Count > 0 )
					node = subs.Children[Math.Clamp( subMaterial, 0, subs.Children.Count - 1 )];
				return node is not null && node.Get( "Shader", "" ).Equals( "Vegetation", StringComparison.OrdinalIgnoreCase )
					&& ( node.Get( "StringGenMask", "" ).Contains( "%DETAIL_BENDING", StringComparison.OrdinalIgnoreCase ) || node.Child( "PublicParams" )?.GetFloat( "VertexAOMultiplier", 0f ) > 0f );
			}
			catch ( Exception )
			{
				return false;
			}
		} );
	}

	readonly ConcurrentDictionary<string, string> _surfaceKinds = new();
	readonly ConcurrentDictionary<string, List<(string Game, string Here, int Weight)>> _gameSurfaces = new();

	/// <summary>
	/// The game's own names for what one of the mount's models is made of ("mat_metal_thin"), each with this
	/// engine's surface it was given and how much of the model it covers, the most first. Empty for other models.
	/// </summary>
	public List<(string Game, string Here, int Weight)> GameSurfacesOf( string model )
	{
		if ( string.IsNullOrEmpty( model ) || !model.StartsWith( "mount://", StringComparison.OrdinalIgnoreCase ) ) return new();
		return _gameSurfaces.GetOrAdd( model, _ =>
		{
			var found = new Dictionary<(string, string), int>();
			try
			{
				string file = model[( model.IndexOf( '/', model.IndexOf( "://", StringComparison.Ordinal ) + 3 ) + 1 )..];
				file = System.IO.Path.ChangeExtension( file, ".cgf" );
				if ( !FileExists( file ) ) file = System.IO.Path.ChangeExtension( file, ".cga" );
				var data = ReadFile( file );
				if ( data is null ) return new();
				var cgf = new CgfFile( data );
				string mtl = FindMaterialFile( file, cgf.MaterialName );
				var root = mtl is null ? null : MaterialFile( mtl );
				var subs = root?.Child( "SubMaterials" );
				foreach ( var part in cgf.Parts )
					foreach ( var subset in part.Subsets )
					{
						var node = subs is not null && subs.Children.Count > 0 ? subs.Children[Math.Clamp( subset.MaterialId, 0, subs.Children.Count - 1 )] : root;
						string said = node?.Get( "SurfaceType", "" ) ?? "";
						if ( !said.StartsWith( "mat_", StringComparison.OrdinalIgnoreCase ) ) continue;
						var key = (said.ToLowerInvariant(), SurfaceKind( file, cgf.MaterialName, subset.MaterialId ));
						found[key] = found.GetValueOrDefault( key ) + subset.IndexCount;
					}
			}
			catch ( Exception )
			{
			}
			return found.OrderByDescending( x => x.Value ).Select( x => (x.Key.Item1, x.Key.Item2, x.Value) ).ToList();
		} );
	}

	/// <summary>
	/// What this engine calls the stuff a sub material is made of, going by what the game's material says it is.
	/// That decides the mark a bullet leaves, the sound of a knock or a step, and how it slides.
	/// </summary>
	public string SurfaceKind( string modelFile, string materialName, int subMaterial )
	{
		string mtl = FindMaterialFile( modelFile, materialName );
		if ( mtl is null ) return "default";

		return _surfaceKinds.GetOrAdd( $"{mtl}#{subMaterial}", _ =>
		{
			try
			{
				var root = MaterialFile( mtl );
				var node = root;
				var subs = root?.Child( "SubMaterials" );
				if ( subs is not null && subs.Children.Count > 0 )
					node = subs.Children[Math.Clamp( subMaterial, 0, subs.Children.Count - 1 )];

				// The material says outright what it is; where it doesn't, its name and its picture's usually do.
				string said = node?.Get( "SurfaceType", "" ) ?? "";
				string found = SurfaceFor( said );
				if ( found is not null ) return found;

				string picture = "";
				foreach ( var texture in node?.Child( "Textures" )?.Children ?? new List<XmlNode>() )
					if ( texture.Get( "Map", "" ) == "Diffuse" ) picture = texture.Get( "File", "" );
				return SurfaceFor( $"{node?.Get( "Name", "" )} {picture}" ) ?? SurfaceFor( mtl ) ?? "default";
			}
			catch ( Exception )
			{
				return "default";
			}
		} );
	}

	static readonly (string Word, string Surface)[] SurfaceWords =
	{
		("glass", "glass"), ("window", "glass"), ("flesh", "flesh"), ("rubber", "rubber"), ("tire", "rubber"), ("tyre", "rubber"),
		("cardboard", "cardboard"), ("carton", "cardboard"), ("paper", "cardboard"),
		("fabric", "fabric"), ("cloth", "fabric"), ("canvas", "fabric"), ("tarp", "fabric"), ("mattress", "fabric"), ("sandbag", "fabric"), ("rope", "fabric"),
		("plastic", "plastic"), ("ceramic", "ceramic"), ("porcelain", "ceramic"),
		("metal", "metal"), ("steel", "metal"), ("iron", "metal"), ("rust", "metal"), ("alumin", "metal"), ("barrel", "metal"), ("pipe", "metal"), ("corrugated", "metal"), ("chrome", "metal"),
		("wood", "wood"), ("plank", "wood"), ("bamboo", "wood"), ("crate", "wood"), ("trunk", "wood"), ("bark", "wood"), ("log", "wood"),
		("grass", "grass"), ("leaf", "grass"), ("leaves", "grass"), ("vegetation", "grass"), ("bush", "grass"), ("fern", "grass"),
		("sand", "dirt"), ("soil", "dirt"), ("mud", "dirt"), ("dirt", "dirt"),
	};

	static string SurfaceFor( string words )
	{
		if ( string.IsNullOrWhiteSpace( words ) ) return null;
		foreach ( var (word, surface) in SurfaceWords )
			if ( words.Contains( word, StringComparison.OrdinalIgnoreCase ) ) return surface;

		// Stone and concrete have no kind of their own here; the plain one is as hard and leaves the same mark.
		return words.Contains( "rock", StringComparison.OrdinalIgnoreCase ) || words.Contains( "concrete", StringComparison.OrdinalIgnoreCase ) || words.Contains( "stone", StringComparison.OrdinalIgnoreCase ) ? "default" : null;
	}

	/// <summary>
	/// A picture the game keeps loose in a level's folder rather than in an archive, such as the level's map seen from
	/// above (Levels/island/island.dds, split into numbered parts). At most <paramref name="largest"/> pixels across.
	/// </summary>
	public byte[] ReadLevelPicture( string level, string file, int largest, out int width, out int height )
	{
		width = height = 0;
		if ( _fileSystem is null ) return null;
		string folder = $"/Game/Levels/{level}/";
		string name = System.IO.Path.ChangeExtension( file.Replace( '\\', '/' ), ".dds" );
		bool Has( string part ) => _fileSystem.FileExists( folder + part );
		byte[] Read( string part )
		{
			if ( !Has( part ) ) return null;
			using var stream = _fileSystem.OpenRead( folder + part, FileMode.Open );
			using var copy = new MemoryStream();
			stream.CopyTo( copy );
			return copy.ToArray();
		}
		try { return DecodePixels( name, false, out width, out height, largest, Read, Has ); }
		catch ( Exception e )
		{
			Log.Warning( $"Crysis: couldn't decode {folder}{name}: {e.Message}" );
			return null;
		}
	}

	/// <summary>The levels the installed game has, by folder name.</summary>
	public IEnumerable<string> LevelNames()
	{
		if ( _fileSystem is null ) yield break;

		foreach ( var folder in _fileSystem.FindDirectory( "/Game/Levels" ) )
		{
			if ( _fileSystem.FileExists( $"/Game/Levels/{folder}/level.pak" ) ) yield return folder;
		}
	}

	/// <summary>Open a level's own archive. The caller closes it.</summary>
	public PakFile OpenLevel( string level, string archive = "level.pak" )
	{
		string path = $"/Game/Levels/{level}/{archive}";
		return _fileSystem.FileExists( path ) ? new PakFile( level, _fileSystem.OpenRead( path, FileMode.Open ) ) : null;
	}

	readonly ConcurrentDictionary<string, List<string>> _brokenParts = new();
	readonly ConcurrentDictionary<string, Model> _partModels = new();

	/// <summary>The parts of a model file that make up its broken state: what remains and the pieces. Empty for most.</summary>
	public List<string> BrokenParts( string file )
	{
		return _brokenParts.GetOrAdd( PakFile.Normalize( file ), name =>
		{
			var found = new List<string>();
			try
			{
				var data = ReadFile( name );
				if ( data is null ) return found;

				var cgf = new CgfFile( data );
				if ( cgf.Parts.All( x => ModelLoader.IsBrokenPart( x.NodeName ) ) ) return found;
				foreach ( var part in cgf.Parts )
					if ( ModelLoader.IsBrokenPart( part.NodeName ) && !found.Contains( part.NodeName )
						&& !part.NodeName.Contains( "occlu", StringComparison.OrdinalIgnoreCase ) && !part.NodeName.Contains( "proxy", StringComparison.OrdinalIgnoreCase ) ) found.Add( part.NodeName );
			}
			catch ( Exception )
			{
			}

			return found;
		} );
	}

	/// <summary>
	/// A model file built to be walked into rather than pushed about: it collides with its real shape,
	/// doorways and all, where the usual model of a small thing is wrapped in one solid shape so it can be moved.
	/// For things that stand fixed in a level, such as a hut.
	/// </summary>
	public Model LoadHollow( string file )
	{
		file = PakFile.Normalize( file );
		return _partModels.GetOrAdd( $"{file}#hollow", key =>
		{
			try
			{
				return ModelLoader.Build( this, file, AssetPath( $"{file}_hollow.vmdl" ), null, true );
			}
			catch ( Exception e )
			{
				Log.Warning( $"Crysis: couldn't build {key}: {e.Message}" );
				return null;
			}
		} );
	}

	/// <summary>
	/// One named part of a model file with its own triangles to stand against rather than one solid shape: a wall with a
	/// doorway keeps the doorway open. Only for a part that stands still.
	/// </summary>
	public Model LoadHollowPart( string file, string part )
	{
		file = PakFile.Normalize( file );
		return _partModels.GetOrAdd( $"{file}#{part}#hollow", key =>
		{
			try
			{
				return ModelLoader.Build( this, file, AssetPath( $"{file}_{part.TrimStart( (char)36 )}_hollow.vmdl" ), x => x == part, true );
			}
			catch ( Exception e )
			{
				Log.Warning( $"Crysis: couldn't build {key}: {e.Message}" );
				return null;
			}
		} );
	}

	/// <summary>One named part of a model file as a model of its own.</summary>
	public Model LoadPart( string file, string part, string material = null )
	{
		file = PakFile.Normalize( file );
		string worn = material is null ? "" : "_" + System.IO.Path.GetFileNameWithoutExtension( material );
		return _partModels.GetOrAdd( $"{file}#{part}{worn}", key =>
		{
			try
			{
				return ModelLoader.Build( this, file, AssetPath( $"{file}_{part.TrimStart( (char)36 )}{worn}.vmdl" ), x => x == part, false, material );
			}
			catch ( Exception e )
			{
				Log.Warning( $"Crysis: couldn't build {key}: {e.Message}" );
				return null;
			}
		} );
	}

	/// <summary>
	/// One named part of a model file, only in the materials <paramref name="keepMaterial"/> picks by name: a rotor's
	/// blades apart from its blur. <paramref name="tag"/> tells one such pick from another.
	/// </summary>
	public Model LoadPart( string file, string part, string material, Func<string, bool> keepMaterial, string tag )
	{
		file = PakFile.Normalize( file );
		string worn = material is null ? "" : "_" + System.IO.Path.GetFileNameWithoutExtension( material );
		return _partModels.GetOrAdd( $"{file}#{part}{worn}~{tag}", key =>
		{
			try
			{
				return ModelLoader.Build( this, file, AssetPath( $"{file}_{part.TrimStart( (char)36 )}{worn}_{tag}.vmdl" ), x => x == part, false, material, keepMaterial );
			}
			catch ( Exception e )
			{
				Log.Warning( $"Crysis: couldn't build {key}: {e.Message}" );
				return null;
			}
		} );
	}

	readonly System.Collections.Concurrent.ConcurrentDictionary<string, Vector3[]> _subsetPoints = new();

	/// <summary>
	/// The middle of what a model draws with one of its named sub materials, in the mount's model space; null when
	/// the model has none. <paramref name="model"/> is the model's path as the mount serves it.
	/// </summary>
	public Vector3? SubsetMiddle( string model, string subMaterial )
	{
		var points = SubsetPoints( model, subMaterial );
		if ( points is not { Length: > 0 } ) return null;
		var sum = Vector3.Zero;
		foreach ( var point in points ) sum += point;
		return sum / points.Length;
	}

	/// <summary>The points of what a model draws with one of its named sub materials, in the mount's model space; null when it has none.</summary>
	public Vector3[] SubsetPoints( string model, string subMaterial )
	{
		if ( string.IsNullOrEmpty( model ) ) return null;
		return _subsetPoints.GetOrAdd( $"{model}#{subMaterial}", _ =>
		{
			try
			{
				string file = model;
				int scheme = file.IndexOf( "://", StringComparison.Ordinal );
				if ( scheme >= 0 ) file = file[( file.IndexOf( '/', scheme + 3 ) + 1 )..];
				file = System.IO.Path.ChangeExtension( file, ".cgf" );
				var data = ReadFile( file );
				if ( data is null ) return null;
				var cgf = new CgfFile( data );
				var found = new List<Vector3>();
				foreach ( var part in cgf.Parts )
					foreach ( var subset in part.Subsets )
					{
						if ( !string.Equals( SubMaterialName( file, cgf.MaterialName, subset.MaterialId ), subMaterial, StringComparison.OrdinalIgnoreCase ) ) continue;
						for ( int i = subset.FirstIndex; i < subset.FirstIndex + subset.IndexCount && i < part.Indices.Length; i++ )
							found.Add( ToScene( part.Positions[part.Indices[i]] ) );
					}
				return found.Count > 0 ? found.ToArray() : null;
			}
			catch ( Exception )
			{
				return null;
			}
		} );
	}

	readonly System.Collections.Concurrent.ConcurrentDictionary<string, Vector3[]> _modelPoints = new();

	/// <summary>Every point of a model's mesh as the game's file has it, in the mount's model space; null when unreadable.</summary>
	public Vector3[] ModelPoints( string model )
	{
		if ( string.IsNullOrEmpty( model ) ) return null;
		return _modelPoints.GetOrAdd( model, _ =>
		{
			try
			{
				string file = model;
				int scheme = file.IndexOf( "://", StringComparison.Ordinal );
				if ( scheme >= 0 ) file = file[( file.IndexOf( '/', scheme + 3 ) + 1 )..];
				file = System.IO.Path.ChangeExtension( file, ".cgf" );
				var data = ReadFile( file );
				if ( data is null ) return null;
				return new CgfFile( data ).Parts.SelectMany( x => x.Positions ).Select( ToScene ).ToArray();
			}
			catch ( Exception )
			{
				return null;
			}
		} );
	}

	/// <summary>The name the game's material file gives one of the mount's materials made from it ("file.mtl#index"), or null.</summary>
	public string SubMaterialOf( Material material )
	{
		string path = material?.ResourcePath ?? material?.Name;
		if ( string.IsNullOrEmpty( path ) ) return null;
		int at = path.IndexOf( "materials/", StringComparison.OrdinalIgnoreCase ), hash = path.LastIndexOf( '#' );
		if ( at < 0 || hash < at ) return null;
		string mtl = path[( at + "materials/".Length )..hash];
		if ( !int.TryParse( path[( hash + 1 )..], out int index ) ) return null;
		try
		{
			var root = MaterialFile( mtl );
			var subs = root?.Child( "SubMaterials" );
			if ( subs is null || subs.Children.Count == 0 ) return root?.Get( "Name" );
			return index >= 0 && index < subs.Children.Count ? subs.Children[index].Get( "Name" ) : null;
		}
		catch ( Exception )
		{
			return null;
		}
	}

	/// <summary>The name a sub material of a model's material file gives itself, or null.</summary>
	public string SubMaterialName( string modelFile, string materialName, int subMaterial )
	{
		string mtl = FindMaterialFile( modelFile, materialName );
		if ( mtl is null ) return null;
		try
		{
			var root = MaterialFile( mtl );
			var subs = root?.Child( "SubMaterials" );
			if ( subs is null || subs.Children.Count == 0 ) return root?.Get( "Name" );
			return subs.Children[Math.Clamp( subMaterial, 0, subs.Children.Count - 1 )].Get( "Name" );
		}
		catch ( Exception )
		{
			return null;
		}
	}

	/// <summary>A model file without some of its named parts, as a model of its own: a vehicle's body without its wheels.</summary>
	public Model LoadWithout( string file, ICollection<string> parts, string material = null )
	{
		file = PakFile.Normalize( file );
		string worn = material is null ? "" : "_" + System.IO.Path.GetFileNameWithoutExtension( material );
		return _partModels.GetOrAdd( $"{file}#without{worn}:{string.Join( ",", parts.OrderBy( x => x, StringComparer.OrdinalIgnoreCase ) )}", key =>
		{
			try
			{
				var left = new HashSet<string>( parts, StringComparer.OrdinalIgnoreCase );
				return ModelLoader.Build( this, file, AssetPath( $"{file}_body{worn}.vmdl" ), x => x is not null && !left.Contains( x ) && !ModelLoader.IsBrokenPart( x ), false, material );
			}
			catch ( Exception e )
			{
				Log.Warning( $"Crysis: couldn't build {key}: {e.Message}" );
				return null;
			}
		} );
	}

	readonly ConcurrentDictionary<string, List<string>> _structureParts = new();

	/// <summary>
	/// The parts of a model file the game holds together with joints, so that they can come apart one by one:
	/// the walls and roof sheets of a hut, the boards of a fence. Empty for anything made in one piece.
	/// </summary>
	public List<string> StructureParts( string file )
	{
		return _structureParts.GetOrAdd( PakFile.Normalize( file ), name =>
		{
			var found = new List<string>();
			try
			{
				var data = ReadFile( name );
				if ( data is null ) return found;

				var cgf = new CgfFile( data );
				if ( !cgf.Helpers.Any( x => x.Name is not null && x.Name.StartsWith( "$joint", StringComparison.OrdinalIgnoreCase ) ) ) return found;

				foreach ( var part in cgf.Parts )
					if ( !ModelLoader.IsBrokenPart( part.NodeName ) && !string.IsNullOrEmpty( part.NodeName ) && !found.Contains( part.NodeName ) ) found.Add( part.NodeName );
				if ( found.Count < 3 ) found.Clear();
			}
			catch ( Exception )
			{
				found.Clear();
			}

			return found;
		} );
	}

	Material _cloak;

	/// <summary>
	/// What a cloaked suit, its arms and its weapon are drawn with: the mount's cloak shader with the game's own weave,
	/// noise and spark colours. One for all, its strength set as the cloak comes and goes.
	/// </summary>
	public Material CloakMaterial
	{
		get
		{
			if ( _cloak is not null ) return _cloak;
			var weave = LoadTexture( "shaders/engineassets/textures/hex_ddn.dds", true );
			var noise = LoadTexture( "shaders/engineassets/textures/perlinnoise_sum.dds", false );
			var sparks = LoadTexture( "shaders/engineassets/textures/palette/cloak_sparks.dds", false );
			lock ( _createLock )
			{
				_cloak ??= Material.Create( AssetPath( "materials/cloak" ), "shaders/crytek/cloak.shader" );
				if ( weave is not null ) _cloak.Set( "Weave", weave );
				if ( noise is not null ) _cloak.Set( "Noise", noise );
				if ( sparks is not null ) _cloak.Set( "SparkColors", sparks );
			}
			return _cloak;
		}
	}

	Material _cloakScreen;

	/// <summary>
	/// The cloak shader drawing nothing, for a sheet held across the whole view while anything is cloaked: the engine
	/// copies only the part of the frame its readers cover, and the game's cloak reads from a copy of all of it.
	/// </summary>
	public Material CloakScreenMaterial
	{
		get
		{
			if ( _cloakScreen is not null ) return _cloakScreen;
			lock ( _createLock )
			{
				_cloakScreen ??= Material.Create( AssetPath( "materials/cloak_screen" ), "shaders/crytek/cloak.shader" );
				_cloakScreen.Set( "Unseen", 1f );
			}
			return _cloakScreen;
		}
	}

	/// <summary>A see-through material of one colour, for water.</summary>
	public Material CreateTintMaterial( string name, Color tint, float opacity )
	{
		lock ( _createLock )
		{
			var material = Material.Create( AssetPath( "materials/" + name ), "shaders/complex.shader" );
			material.SetFeature( "F_TRANSLUCENT", 1 );
			material.Set( "Color", Texture.White );
			SetSurfaceDefaults( material, null );
			_black ??= Solid( AssetPath( "materials/black" ), 0, 0, 0 );
			material.Set( "Roughness", _black );
			Put( material, "ColorTint", tint );
			Put( material, "OpacityScale", opacity );
			return material;
		}
	}

	/// <summary>A plainly lit material showing one image, for ground whose colour comes as a single picture.</summary>
	public Material CreateColorMaterial( string name, Texture color, Texture grain = null, float grainRepeats = 0f )
	{
		lock ( _createLock )
		{
			var material = Material.Create( AssetPath( "materials/" + name ), "shaders/complex.shader" );

			// A second picture, repeated many times over, lightens and darkens the first: fine grain over broad colour.
			if ( grain is not null && grainRepeats > 0f ) material.SetFeature( "F_DETAIL_TEXTURE", 1 );

			material.Set( "Color", color ?? Texture.White );
			SetSurfaceDefaults( material, null );

			if ( grain is not null && grainRepeats > 0f )
			{
				material.Set( "Detail", grain );
				material.Set( "g_tDetail", grain );
				material.Set( "TextureDetail", grain );

				// Where the grain shows is governed by a mask that starts out empty: it is wanted everywhere.
				material.Set( "DetailMask", Texture.White );
				material.Set( "g_tDetailMask", Texture.White );
				material.Set( "TextureDetailMask", Texture.White );
				Put( material, "DetailBlendToFull", 0f );
				Put( material, "DetailBlendFactor", 1f );
				Put( material, "DetailTexCoordScale", new Vector2( grainRepeats, grainRepeats ) );
			}

			return material;
		}
	}

	/// <summary>
	/// The picture and the relief of one of the game's ground materials. False when it has no picture.
	/// </summary>
	public bool LoadSurfaceTextures( string material, out Texture color, out Texture relief )
	{
		color = relief = null;
		try
		{
			string mtl = FindMaterialFile( "terrain.cgf", PakFile.Normalize( material ) );
			var root = mtl is null ? null : MaterialFile( mtl );
			if ( root is null ) return false;

			var node = root.Child( "SubMaterials" )?.Children.FirstOrDefault() ?? root;
			foreach ( var texture in node.Child( "Textures" )?.ChildrenNamed( "Texture" ) ?? Enumerable.Empty<XmlNode>() )
			{
				string map = texture.Get( "Map", "" );
				string file = ResolveTexture( texture.Get( "File" ) );
				if ( file is null ) continue;
				if ( map.Equals( "Diffuse", StringComparison.OrdinalIgnoreCase ) ) color = LoadTexture( file, false );
				else if ( map.Equals( "Bumpmap", StringComparison.OrdinalIgnoreCase ) || map.Equals( "Normal", StringComparison.OrdinalIgnoreCase ) ) relief = LoadTexture( file, true );
			}
		}
		catch ( Exception e )
		{
			Log.Warning( $"Crysis: couldn't read ground material {material}: {e.Message}" );
		}

		return color is not null;
	}

	/// <summary>
	/// Ground as the game layers it: a kind of ground's own picture and relief repeated close up, tinted by the one
	/// broad picture that colours the whole square. The broad picture rides on the mesh's second set of coordinates.
	/// </summary>
	public Material CreateGroundMaterial( string name, Texture surface, Texture relief, Texture cover )
	{
		lock ( _createLock )
		{
			var material = Material.Create( AssetPath( "materials/" + name ), "shaders/complex.shader" );
			material.SetFeature( "F_DETAIL_TEXTURE", 1 );
			material.SetFeature( "F_SECONDARY_UV", 1 );

			material.Set( "Color", surface ?? Texture.White );
			SetSurfaceDefaults( material, relief );

			// The layering doubles what it multiplies; halving the ground's own picture first leaves the two simply
			// multiplied, so pale sand keeps its shading instead of burning out to white.
			Put( material, "ColorTint", new Color( 0.62f, 0.62f, 0.62f ) );

			material.Set( "Detail", cover );
			material.Set( "g_tDetail", cover );
			material.Set( "TextureDetail", cover );
			material.Set( "DetailMask", Texture.White );
			material.Set( "g_tDetailMask", Texture.White );
			material.Set( "TextureDetailMask", Texture.White );
			Put( material, "UseSecondaryUvForDetailTexture", true );
			Put( material, "UseSecondaryUvForDetailMask", true );
			Put( material, "DetailBlendFactor", 1f );
			Put( material, "DetailBlendToFull", 0f );
			Put( material, "DetailTexCoordScale", new Vector2( 1f, 1f ) );
			return material;
		}
	}

	readonly ConcurrentDictionary<string, Texture> _grains = new();

	/// <summary>
	/// The picture of one of the game's ground materials, reduced to its light and dark: grey where it is of
	/// average brightness, lighter and darker where it is not. Laid over a colour it adds grain without changing the colour.
	/// </summary>
	public Texture LoadGrain( string material )
	{
		return _grains.GetOrAdd( PakFile.Normalize( material ), key =>
		{
			try
			{
				string mtl = FindMaterialFile( "terrain.cgf", key );
				var root = mtl is null ? null : MaterialFile( mtl );
				if ( root is null ) return null;

				var node = root.Child( "SubMaterials" )?.Children.FirstOrDefault() ?? root;
				string file = null;
				foreach ( var texture in node.Child( "Textures" )?.ChildrenNamed( "Texture" ) ?? Enumerable.Empty<XmlNode>() )
					if ( texture.Get( "Map", "" ).Equals( "Diffuse", StringComparison.OrdinalIgnoreCase ) ) file = ResolveTexture( texture.Get( "File" ) );
				if ( file is null ) return null;

				var rgba = DecodePixels( file, false, out int width, out int height );
				if ( rgba is null || width == 0 || height == 0 ) return null;

				double sum = 0;
				for ( int i = 0; i < rgba.Length; i += 4 ) sum += rgba[i] * 0.3 + rgba[i + 1] * 0.59 + rgba[i + 2] * 0.11;
				float mean = (float)( sum / ( rgba.Length / 4 ) );

				var pixels = new byte[rgba.Length];
				for ( int i = 0; i < rgba.Length; i += 4 )
				{
					float light = rgba[i] * 0.3f + rgba[i + 1] * 0.59f + rgba[i + 2] * 0.11f;
					byte grey = (byte)Math.Clamp( 128f + ( light - mean ) * 2.2f, 0f, 255f );
					pixels[i] = pixels[i + 1] = pixels[i + 2] = grey;
					pixels[i + 3] = 255;
				}

				lock ( _createLock )
				{
					return Texture.Create( width, height, ImageFormat.RGBA8888 )
						.WithName( AssetPath( "grain/" + key ) )
						.WithData( pixels )
						.WithMips()
						.Finish();
				}
			}
			catch ( Exception e )
			{
				Log.Warning( $"Crysis: couldn't make ground grain from {key}: {e.Message}" );
				return null;
			}
		} );
	}

	/// <summary>
	/// The material a worn part is dressed in: the one its character definition names, or, where the game ships no
	/// such file, the part's own, as the game falls back to it (so what the own one marks as never drawn stays unseen).
	/// </summary>
	public string WornMaterial( string modelFile, string named, string own )
	{
		if ( string.IsNullOrEmpty( named ) ) return own;
		return FindMaterialFile( modelFile, named ) is not null || string.IsNullOrEmpty( own ) ? named : own;
	}

	string FindMaterialFile( string modelFile, string materialName )
	{
		modelFile = PakFile.Normalize( modelFile );
		string folder = modelFile[..(modelFile.LastIndexOf( '/' ) + 1)];

		if ( !string.IsNullOrEmpty( materialName ) )
		{
			string name = PakFile.Normalize( materialName );
			if ( name.EndsWith( ".mtl" ) ) name = name[..^4];

			if ( name.Contains( '/' ) && _files.ContainsKey( name + ".mtl" ) ) return name + ".mtl";
			string leaf = name[(name.LastIndexOf( '/' ) + 1)..];
			if ( _files.ContainsKey( folder + leaf + ".mtl" ) ) return folder + leaf + ".mtl";
		}

		int dot = modelFile.LastIndexOf( '.' );
		string beside = modelFile[..dot] + ".mtl";
		return _files.ContainsKey( beside ) ? beside : null;
	}

	Material Fallback
	{
		get
		{
			if ( _fallback is not null ) return _fallback;
			lock ( _createLock )
			{
				_fallback ??= Material.Create( AssetPath( "materials/fallback" ), "shaders/complex.shader" );
				// The game's own stand-in for a material it can't find is a plain mid grey, which sits quietly among
				// textured surfaces where white would glare.
				_fallback.Set( "Color", Grey( 128 ) );
				SetSurfaceDefaults( _fallback, null );
			}

			return _fallback;
		}
	}

	Texture _flatNormal, _rough, _black;

	static Texture Solid( string name, byte r, byte g, byte b )
	{
		var pixels = new byte[4 * 4 * 4];
		for ( int i = 0; i < pixels.Length; i += 4 )
		{
			pixels[i] = r;
			pixels[i + 1] = g;
			pixels[i + 2] = b;
			pixels[i + 3] = 255;
		}

		return Texture.Create( 4, 4, ImageFormat.RGBA8888 ).WithName( name ).WithData( pixels ).Finish();
	}

	/// <summary>
	/// Every surface input the game's material doesn't provide has to be given a plain value: the shader
	/// fills an input left empty with a checkerboard, which shows as dark squares wherever light is indirect.
	/// Call with the creation lock held.
	/// </summary>
	void SetSurfaceDefaults( Material material, Texture normal )
	{
		_flatNormal ??= Solid( AssetPath( "materials/flat_normal" ), 128, 128, 255 );
		_rough ??= Solid( AssetPath( "materials/rough" ), 200, 200, 200 );
		_black ??= Solid( AssetPath( "materials/black" ), 0, 0, 0 );

		material.Set( "Normal", normal ?? _flatNormal );
		material.Set( "Roughness", _rough );
		material.Set( "Metalness", _black );
		material.Set( "AmbientOcclusion", Texture.White );
	}

	/// <summary>The picture a material gives for one of its maps, if the installed game has it.</summary>
	Texture MapOf( XmlNode node, string map, bool normal )
	{
		foreach ( var texture in node.Child( "Textures" )?.ChildrenNamed( "Texture" ) ?? Enumerable.Empty<XmlNode>() )
			if ( texture.Get( "Map", "" ).Equals( map, StringComparison.OrdinalIgnoreCase ) && ResolveTexture( texture.Get( "File" ) ) is { } found )
				return LoadTexture( found, normal );
		return null;
	}

	/// <summary>
	/// A reflex sight's glass: clear, with its mark seen far off along the sight, as large and as bright as the
	/// game's material says. Without the mark's picture it is left clear.
	/// </summary>
	Material CreateSightGlass( XmlNode node, string key )
	{
		var mark = MapOf( node, "Diffuse", false );
		if ( mark is null ) return null;
		var says = node.Child( "PublicParams" );
		lock ( _createLock )
		{
			var glass = Material.Create( AssetPath( "materials/" + key ), "shaders/crytek/reflex.shader" );
			glass.SetFeature( "Glow", 1 );
			glass.Set( "Glow", true );
			glass.Set( "Mark", mark );
			glass.Set( "MarkScale", Math.Clamp( says?.GetFloat( "ScopeScale", 80f ) ?? 80f, 1f, 400f ) );
			glass.Set( "MarkBrightness", Math.Clamp( says?.GetFloat( "ScopeColorMultiplier", 160f ) ?? 160f, 0f, 400f ) );
			glass.Set( "Shimmer", Math.Clamp( says?.GetFloat( "NoiseScale", 0.75f ) ?? 0.75f, 0f, 2f ) );
			return glass;
		}
	}

	/// <summary>
	/// A scope's front glass, as the game's scope shader draws it: the scene through it at the scope's scale and centre,
	/// the sky mirrored towards its rim, laid on the glass's own coating, as much as the game's material says.
	/// </summary>
	Material CreateLens( XmlNode node, string key )
	{
		var says = node.Child( "PublicParams" );
		var relief = MapOf( node, "Bumpmap", true );
		var sky = MapOf( node, "Environment", false );
		var coating = MapOf( node, "Diffuse", false );
		lock ( _createLock )
		{
			_flatNormal ??= Solid( AssetPath( "materials/flat_normal" ), 128, 128, 255 );
			_black ??= Solid( AssetPath( "materials/black" ), 0, 0, 0 );
			var lens = Material.Create( AssetPath( "materials/" + key ), "shaders/crytek/lens.shader" );
			lens.SetFeature( "Window", 1 );
			lens.Set( "Window", true );
			lens.Set( "Relief", relief ?? _flatNormal );
			lens.Set( "Sky", sky ?? _black );
			lens.Set( "Coating", coating ?? Texture.White );
			var tint = ParseColor( says?.Get( "LensColor" ) );
			lens.Set( "LensColor", new Vector3( tint.r, tint.g, tint.b ) );
			var glass = ParseColor( node.Get( "Diffuse", "1,1,1" ) );
			lens.Set( "GlassColor", new Vector3( glass.r, glass.g, glass.b ) );
			lens.Set( "Mirroring", Math.Clamp( says?.GetFloat( "ReflectionAmount", 0.85f ) ?? 0.85f, 0f, 1f ) );
			lens.Set( "SeeThrough", Math.Clamp( says?.GetFloat( "RefractionAmount", 1f ) ?? 1f, 0f, 1f ) );
			lens.Set( "RimBias", Math.Clamp( says?.GetFloat( "FresnelBias", 0.7f ) ?? 0.7f, 0f, 1f ) );
			lens.Set( "Bending", Math.Clamp( says?.GetFloat( "ScopeRefrBumpScale", 0.1f ) ?? 0.1f, 0f, 2f ) );
			lens.Set( "CenterX", Math.Clamp( says?.GetFloat( "ScopeCenterX", 0f ) ?? 0f, -1f, 1f ) );
			lens.Set( "CenterY", Math.Clamp( says?.GetFloat( "ScopeCenterY", 0f ) ?? 0f, -1f, 1f ) );
			lens.Set( "Scale", Math.Clamp( says?.GetFloat( "ScopeScale", 1f ) ?? 1f, 0.05f, 10f ) );
			return lens;
		}
	}

	/// <summary>
	/// A beam of light made of a mesh, drawn as the game's TemplBeamProc shader draws it: stretched to its length and
	/// radii, coloured from its start to its end colour, brightest seen side on, added to what lies behind it.
	/// </summary>
	Material CreateBeam( XmlNode node, string key )
	{
		var says = node.Child( "PublicParams" );
		var picture = MapOf( node, "Diffuse", false );
		// The game squares its colours from the files (they are kept as seen, the beam's light is worked out in linear terms).
		Vector3 Squared( Color c ) => new( c.r * c.r, c.g * c.g, c.b * c.b );
		lock ( _createLock )
		{
			var beam = Material.Create( AssetPath( "materials/" + key ), "shaders/crytek/beam.shader" );
			beam.SetFeature( "Glow", 1 );
			beam.Set( "Glow", true );
			beam.Set( "Color", picture ?? Texture.White );
			beam.Set( "MaterialColor", Squared( ParseColor( node.Get( "Diffuse", "1,1,1" ) ) ) );
			beam.Set( "StartColor", Squared( ParseColor( says?.Get( "StartColor" ) ?? "1,1,1" ) ) );
			beam.Set( "EndColor", Squared( ParseColor( says?.Get( "EndColor" ) ?? "1,1,1" ) ) );
			beam.Set( "FinalMultiplier", says?.GetFloat( "FinalMultiplier", 1f ) ?? 1f );
			beam.Set( "ViewDependency", says?.GetFloat( "viewDependencyFactor", 2f ) ?? 2f );
			beam.Set( "SoftIntersection", says?.GetFloat( "SoftIntersectionFactor", 1f ) ?? 1f );
			beam.Set( "BeamLength", says?.GetFloat( "BeamLength", 10f ) ?? 10f );
			beam.Set( "OrigLength", says?.GetFloat( "OrigLength", 10f ) ?? 10f );
			beam.Set( "OrigWidth", says?.GetFloat( "OrigWidth", 1f ) ?? 1f );
			beam.Set( "StartRadius", says?.GetFloat( "StartRadius", 1f ) ?? 1f );
			beam.Set( "EndRadius", says?.GetFloat( "EndRadius", 2f ) ?? 2f );
			beam.Set( "UnitScale", Scale );
			// A muzzle flash is a beam the game does not reshape (its shader's MUZZLEFLASH option).
			beam.Set( "Shaped", key.Contains( "muzzle", StringComparison.OrdinalIgnoreCase ) ? 0f : 1f );
			return beam;
		}
	}

	/// <summary>
	/// Glass as the game's Glass shader draws it: the scene behind bent by its relief and tinted by its colour, its own
	/// colour lit, the environment mirrored by its Fresnel term, all with the material's own values.
	/// </summary>
	Material CreateGlass( XmlNode node, string key )
	{
		var says = node.Child( "PublicParams" );
		var picture = MapOf( node, "Diffuse", false );
		var relief = MapOf( node, "Bumpmap", true );
		var gloss = MapOf( node, "Specular", false );
		XmlNode laid = null;
		foreach ( var texture in node.Child( "Textures" )?.ChildrenNamed( "Texture" ) ?? Enumerable.Empty<XmlNode>() )
			if ( texture.Get( "Map", "" ).Equals( "Diffuse", StringComparison.OrdinalIgnoreCase ) ) laid = texture.Child( "TexMod" );
		string asks = node.Get( "StringGenMask", "" );
		bool mirrors = asks.Contains( "%ENVIRONMENT_MAP", StringComparison.OrdinalIgnoreCase ) || MapOf( node, "Environment", false ) is not null
			|| ( node.Child( "Textures" )?.ChildrenNamed( "Texture" ).Any( t => t.Get( "Map", "" ).Equals( "Environment", StringComparison.OrdinalIgnoreCase ) ) ?? false );
		Vector3 Linear( Color c ) => new( c.r, c.g, c.b );
		lock ( _createLock )
		{
			_flatNormal ??= Solid( AssetPath( "materials/flat_normal" ), 128, 128, 255 );
			var glass = Material.Create( AssetPath( "materials/" + key ), "shaders/crytek/glass.shader" );
			glass.SetFeature( "Clear", 1 );
			glass.Set( "Clear", true );
			glass.Set( "Color", picture ?? Texture.White );
			glass.Set( "Normal", relief ?? _flatNormal );
			glass.Set( "Gloss", gloss ?? Texture.White );
			if ( laid is not null )
			{
				float across = laid.GetFloat( "TileU", 1f ), down = laid.GetFloat( "TileV", 1f );
				glass.Set( "Repeats", new Vector2( MathF.Abs( across ) < 0.001f ? 1f : across, MathF.Abs( down ) < 0.001f ? 1f : down ) );
			}
			glass.Set( "MaterialColor", Linear( ParseColor( node.Get( "Diffuse", "1,1,1" ) ) ) );
			glass.Set( "SpecularColor", Linear( ParseColor( node.Get( "Specular", "1,1,1" ) ) ) );
			glass.Set( "FilterColor", Linear( ParseColor( says?.Get( "FilterColor" ) ?? "1,1,1" ) ) );
			glass.Set( "Opacity", Math.Clamp( node.GetFloat( "Opacity", 1f ), 0f, 1f ) );
			// The game's shininess is a specular power up to 255: the higher, the smoother.
			glass.Set( "Smoothness", Math.Clamp( MathF.Log( MathF.Max( node.GetFloat( "Shininess", 64f ), 1f ) ) / MathF.Log( 255f ), 0f, 1f ) );
			glass.Set( "TintAmount", Math.Clamp( says?.GetFloat( "TintAmount", 1f ) ?? 1f, 0f, 1f ) );
			glass.Set( "RefrBumpScale", says?.GetFloat( "RefrBumpScale", 0.1f ) ?? 0.1f );
			glass.Set( "RefrDepthScale", says?.GetFloat( "RefrDepthScale", 0f ) ?? 0f );
			glass.Set( "FresnelBias", says?.GetFloat( "FresnelBias", 1f ) ?? 1f );
			glass.Set( "FresnelScale", says?.GetFloat( "FresnelScale", 1f ) ?? 1f );
			glass.Set( "FresnelPower", says?.GetFloat( "FresnelPower", 4f ) ?? 4f );
			glass.Set( "BackLightScale", says?.GetFloat( "BackLightScale", 1f ) ?? 1f );
			glass.Set( "Mirrors", mirrors ? 1f : 0f );
			glass.Set( "UnitScale", Scale );
			return glass;
		}
	}

	/// <summary>
	/// Ice as the game's Ice shader draws it: lit, glowing inside in its scatter colour, with its air bubbles, layer picture
	/// and mirrored environment where its options (the bits of its GenMask, as the game's Ice.ext names them) ask for them.
	/// </summary>
	Material CreateIce( XmlNode node, string key )
	{
		var says = node.Child( "PublicParams" );
		var picture = MapOf( node, "Diffuse", false );
		var relief = MapOf( node, "Bumpmap", true );
		var gloss = MapOf( node, "Specular", false );
		var bubbles = MapOf( node, "Decal", false );
		var layers = MapOf( node, "Opacity", false );
		XmlNode laid = null;
		foreach ( var texture in node.Child( "Textures" )?.ChildrenNamed( "Texture" ) ?? Enumerable.Empty<XmlNode>() )
			if ( texture.Get( "Map", "" ).Equals( "Diffuse", StringComparison.OrdinalIgnoreCase ) ) laid = texture.Child( "TexMod" );
		// The options by name where the material names them; its older files give only a GenMask in bits of the original
		// game's, which the installed Ice.ext no longer numbers alike, so there the pictures it is given stand for them.
		string asks = node.Get( "StringGenMask", "" );
		bool hasEnvironment = node.Child( "Textures" )?.ChildrenNamed( "Texture" ).Any( t => t.Get( "Map", "" ).Equals( "Environment", StringComparison.OrdinalIgnoreCase ) ) ?? false;
		bool Asks( string option, bool given ) => asks.Length > 0 ? asks.Contains( option, StringComparison.OrdinalIgnoreCase ) : given;
		float Say( string name, float fallback ) => says?.GetFloat( name, fallback ) ?? fallback;
		Vector3 Linear( Color c ) => new( c.r, c.g, c.b );
		lock ( _createLock )
		{
			_flatNormal ??= Solid( AssetPath( "materials/flat_normal" ), 128, 128, 255 );
			var ice = Material.Create( AssetPath( "materials/" + key ), "shaders/crytek/ice.shader" );
			ice.Set( "Color", picture ?? Texture.White );
			ice.Set( "Normal", relief ?? _flatNormal );
			ice.Set( "Gloss", gloss ?? Texture.White );
			ice.Set( "Bubbles", bubbles ?? Texture.Black );
			ice.Set( "Layers", layers ?? Texture.Black );
			if ( laid is not null )
			{
				float across = laid.GetFloat( "TileU", 1f ), down = laid.GetFloat( "TileV", 1f );
				ice.Set( "Repeats", new Vector2( MathF.Abs( across ) < 0.001f ? 1f : across, MathF.Abs( down ) < 0.001f ? 1f : down ) );
			}
			ice.Set( "MaterialColor", Linear( ParseColor( node.Get( "Diffuse", "1,1,1" ) ) ) );
			ice.Set( "SpecularColor", Linear( ParseColor( node.Get( "Specular", "1,1,1" ) ) ) );
			ice.Set( "ScatterColor", Linear( ParseColor( says?.Get( "scatterShadowColor" ) ?? "0.14,0.827,0.89" ) ) );
			ice.Set( "Smoothness", Math.Clamp( MathF.Log( MathF.Max( node.GetFloat( "Shininess", 10f ), 1f ) ) / MathF.Log( 255f ), 0f, 1f ) );
			ice.Set( "ReflectAmount", Say( "fReflectAmount", 1f ) );
			ice.Set( "HasBubbles", Asks( "%PARALLAX_AIR_BUBBLES", bubbles is not null ) && bubbles is not null ? 1f : 0f );
			ice.Set( "HasLayers", Asks( "%LAYERSALPHABLEND", layers is not null ) && layers is not null ? 1f : 0f );
			ice.Set( "Mirrors", Asks( "%ENVCMSPEC", hasEnvironment ) ? 1f : 0f );
			ice.Set( "AirBubblesOffsetScale", Say( "AirBubblesOffsetScale", 0f ) );
			ice.Set( "AirBubblesVisibility", Say( "AirBubblesVisibility", 0f ) );
			ice.Set( "AirBubblesTilesScale", Say( "AirBubblesTilesScale", 1f ) );
			ice.Set( "AirBubblesShift", Say( "AirBubblesShift", 0.1f ) );
			return ice;
		}
	}

	/// <summary>
	/// A hologram as the game's Hologram shader draws it: light added at its rim in its edge colour, broken up by the
	/// engine's interference picture, with the material's own values.
	/// </summary>
	Texture _noiseTiles;

	/// <summary>
	/// The engine's volume of noise (shaders/engineassets/textures/noise3d.dds: 128 texels each way, one channel) laid out
	/// flat for a material, which takes no volumes: 16 tiles across and 8 down, one to a slice, each with a one-texel
	/// border copied from its far side so that reading across its edge wraps as the volume does.
	/// </summary>
	/// <summary>
	/// The material a lamp names (its Material attribute), the file's own root or its first sub material, or null.
	/// </summary>
	public XmlNode LampMaterial( string mtl )
	{
		if ( string.IsNullOrWhiteSpace( mtl ) ) return null;
		string path = PakFile.Normalize( mtl );
		if ( !path.EndsWith( ".mtl" ) ) path += ".mtl";
		var root = MaterialFile( path );
		if ( root is null ) return null;
		if ( !string.IsNullOrEmpty( root.Get( "Shader" ) ) ) return root;
		return root.Child( "SubMaterials" )?.Children.FirstOrDefault( x => !string.IsNullOrEmpty( x.Get( "Shader" ) ) );
	}

	/// <summary>One of the game's pictures named as the editor names it (.tif), read from its .dds.</summary>
	public Texture LampPicture( string file )
	{
		if ( string.IsNullOrWhiteSpace( file ) ) return null;
		return LoadTexture( Path.ChangeExtension( PakFile.Normalize( file ), ".dds" ), false );
	}

	/// <summary>
	/// The shaft of light of one projecting lamp, as the game's LightBeam shader draws it; the lamp's own place, aim,
	/// cone, reach and colour are set on it by the level.
	/// </summary>
	public Material CreateLampBeam( string key, Texture projector, bool noisy )
	{
		var noise = noisy ? NoiseTiles() : null;
		lock ( _createLock )
		{
			var beam = Material.Create( AssetPath( "materials/" + key ), "shaders/crytek/light_beam.shader" );
			beam.SetFeature( "Glow", 1 );
			beam.Set( "Glow", true );
			beam.SetFeature( "BothSides", 1 );
			beam.Set( "BothSides", true );
			beam.Set( "Projector", projector ?? Texture.White );
			beam.Set( "Noise", noise ?? Texture.White );
			beam.Set( "Noisy", noise is null ? 0f : 1f );
			return beam;
		}
	}

	/// <summary>
	/// The glow round one lamp, as the game's LightFlares shader draws it, with the flare material's picture; the
	/// lamp's colour and size are set on it by the level.
	/// </summary>
	public Material CreateLampFlare( XmlNode node, string key )
	{
		var picture = MapOf( node, "Diffuse", false );
		lock ( _createLock )
		{
			var flare = Material.Create( AssetPath( "materials/" + key ), "shaders/crytek/light_flare.shader" );
			flare.SetFeature( "Glow", 1 );
			flare.Set( "Glow", true );
			flare.Set( "Color", picture ?? Texture.White );
			return flare;
		}
	}

	/// <summary>A colour as the game's files write it ("r,g,b", 0 to 1).</summary>
	public static Color ColorOf( string text ) => ParseColor( text );

	Texture NoiseTiles()
	{
		if ( _noiseTiles is not null ) return _noiseTiles;
		var data = ReadFile( "shaders/engineassets/textures/noise3d.dds" );
		const int size = 128, tile = 130, across = 16, down = 8;
		if ( data is null || data.Length < 128 + size * size * size ) return null;
		int width = across * tile, height = down * tile;
		var pixels = new byte[width * height * 4];
		for ( int slice = 0; slice < size; slice++ )
		{
			int left = ( slice % across ) * tile, top = ( slice / across ) * tile;
			for ( int y = 0; y < tile; y++ )
			{
				int sy = ( y - 1 + size ) % size;
				for ( int x = 0; x < tile; x++ )
				{
					int sx = ( x - 1 + size ) % size;
					byte value = data[128 + ( slice * size + sy ) * size + sx];
					int at = ( ( top + y ) * width + left + x ) * 4;
					pixels[at] = pixels[at + 1] = pixels[at + 2] = value;
					pixels[at + 3] = 255;
				}
			}
		}
		_noiseTiles = Texture.Create( width, height, ImageFormat.RGBA8888 ).WithName( AssetPath( "noise3d_tiles" ) ).WithData( pixels ).Finish();
		return _noiseTiles;
	}

	/// <summary>
	/// The shell of cloud round the alien sphere, as the game's Fx_OuterSphere shader draws it, with the engine's volume of
	/// noise and the game's outer_sphere ramps.
	/// </summary>
	Material CreateOuterSphere( XmlNode node, string key )
	{
		var says = node.Child( "PublicParams" );
		var ramps = LoadTexture( "textures/defaults/outer_sphere.dds", false );
		if ( ramps is null ) return null;
		float Say( string name, float fallback ) => says?.GetFloat( name, fallback ) ?? fallback;
		Vector3 Linear( string text, string fallback ) { var c = ParseColor( text ?? fallback ); return new( c.r, c.g, c.b ); }
		lock ( _createLock )
		{
			var noise = NoiseTiles();
			if ( noise is null ) return null;
			var shell = Material.Create( AssetPath( "materials/" + key ), "shaders/crytek/outer_sphere.shader" );
			shell.SetFeature( "Thins", 1 );
			shell.Set( "Thins", true );
			shell.Set( "Noise", noise );
			shell.Set( "Ramps", ramps );
			shell.Set( "MaterialColor", Linear( node.Get( "Diffuse" ), "1,1,1" ) );
			shell.Set( "PuffBeginColor", Linear( says?.Get( "SmookePuffBeginColor" ), "0.22,0.27,0.29" ) );
			shell.Set( "PuffEndColor", Linear( says?.Get( "SmookePuffEndColor" ), "0.86,0.89,0.91" ) );
			shell.Set( "GroundColor", Linear( says?.Get( "GroundColor" ), "0.62,0.65,0.64" ) );
			shell.Set( "OffsetBump", Say( "OffsetBump", 0.5f ) );
			shell.Set( "SurfaceThickness", Say( "SurfaceThickness", 50f ) );
			shell.Set( "PuffBias", Say( "SmookePuffBias", 1.25f ) );
			shell.Set( "PuffPow", Say( "SmookePuffPow", 1f ) );
			shell.Set( "FinalMultiplier", Say( "FinalMultiplier", 1f ) );
			shell.Set( "SunScattering", Say( "SunScattering", 32f ) );
			shell.Set( "SunMultiplier", Say( "SunMultiplier", 1f ) );
			shell.Set( "Tiling", Say( "Tilling", 1.5f ) );
			shell.Set( "SpeedMultiplier", Say( "SpeedMultiplier", 1f ) );
			return shell;
		}
	}

	/// <summary>
	/// A body of liquid, as the game's Liquid shader draws it: the scene behind fogged to the liquid's colour by how much
	/// of the liquid lies in front of it.
	/// </summary>
	Material CreateLiquid( XmlNode node, string key )
	{
		var says = node.Child( "PublicParams" );
		float Say( string name, float fallback ) => says?.GetFloat( name, fallback ) ?? fallback;
		lock ( _createLock )
		{
			var liquid = Material.Create( AssetPath( "materials/" + key ), "shaders/crytek/liquid.shader" );
			liquid.SetFeature( "Clear", 1 );
			liquid.Set( "Clear", true );
			var c = ParseColor( says?.Get( "LiquidColor" ) ?? "0.1,0.2,0.38" );
			liquid.Set( "LiquidColor", new Vector3( c.r, c.g, c.b ) );
			liquid.Set( "FogDensity", Say( "FogDensity", 0.25f ) );
			liquid.Set( "HdrDynamic", Say( "HDRDynamic", 0f ) );
			return liquid;
		}
	}

	Material CreateHologram( XmlNode node, string key )
	{
		var says = node.Child( "PublicParams" );
		var picture = MapOf( node, "Diffuse", false );
		var relief = MapOf( node, "Bumpmap", true );
		var decal = MapOf( node, "Decal", false );
		var gradient = MapOf( node, "Custom", false );
		var interference = LoadTexture( "shaders/engineassets/textures/interference.dds", false );
		if ( interference is null ) return null;
		XmlNode laid = null;
		foreach ( var texture in node.Child( "Textures" )?.ChildrenNamed( "Texture" ) ?? Enumerable.Empty<XmlNode>() )
			if ( texture.Get( "Map", "" ).Equals( "Diffuse", StringComparison.OrdinalIgnoreCase ) ) laid = texture.Child( "TexMod" );
		float Say( string name, float fallback ) => says?.GetFloat( name, fallback ) ?? fallback;
		var edge = ParseColor( says?.Get( "EdgeColor" ) ?? "1,1,1" );
		lock ( _createLock )
		{
			_flatNormal ??= Solid( AssetPath( "materials/flat_normal" ), 128, 128, 255 );
			var hologram = Material.Create( AssetPath( "materials/" + key ), "shaders/crytek/hologram.shader" );
			hologram.SetFeature( "Glow", 1 );
			hologram.Set( "Glow", true );
			hologram.Set( "Color", picture ?? Texture.White );
			hologram.Set( "Normal", relief ?? _flatNormal );
			hologram.Set( "Decal", decal ?? Texture.White );
			hologram.Set( "Gradient", gradient ?? Texture.White );
			hologram.Set( "Interference", interference );
			if ( laid is not null )
			{
				float across = laid.GetFloat( "TileU", 1f ), down = laid.GetFloat( "TileV", 1f );
				hologram.Set( "Repeats", new Vector2( MathF.Abs( across ) < 0.001f ? 1f : across, MathF.Abs( down ) < 0.001f ? 1f : down ) );
			}
			hologram.Set( "EdgeColor", new Vector3( edge.r, edge.g, edge.b ) );
			hologram.Set( "GlowAmount", node.GetFloat( "GlowAmount", 1f ) );
			hologram.Set( "FresnelBias", Say( "FresnelBias", 0f ) );
			hologram.Set( "FresnelPower", Say( "FresnelPower", 5f ) );
			hologram.Set( "InterferenceSpeedScale", Say( "InterferenceSpeedScale", 1f ) );
			hologram.Set( "InterferenceContrast", Say( "InterferenceContrast", 1f ) );
			hologram.Set( "InterferenceSizeScale", Say( "InterferenceSizeScale", 0.9f ) );
			return hologram;
		}
	}

	/// <summary>
	/// A screen whose picture is a Flash movie (.gfx or .swf): the largest of the pictures the movie carries with it
	/// stands for it, as a still. Null when it carries none.
	/// </summary>
	Texture MoviePicture( XmlNode node )
	{
		string movie = null;
		foreach ( var texture in node.Child( "Textures" )?.ChildrenNamed( "Texture" ) ?? Enumerable.Empty<XmlNode>() )
			if ( texture.Get( "Map", "" ).Equals( "Diffuse", StringComparison.OrdinalIgnoreCase ) ) movie = texture.Get( "File", "" );
		if ( string.IsNullOrEmpty( movie ) ) return null;
		string name = PakFile.Normalize( movie );
		if ( !name.EndsWith( ".gfx", StringComparison.Ordinal ) && !name.EndsWith( ".swf", StringComparison.Ordinal ) ) return null;
		// The pictures a movie carries are kept beside it, named after it: "movie_i12.dds" or "movie_texture_1.dds".
		string stem = name[..^4] + "_";

		string best = null;
		long most = 0;
		foreach ( var file in _files.Keys )
		{
			if ( !file.StartsWith( stem, StringComparison.Ordinal ) ) continue;
			string after = file[stem.Length..];
			if ( !( after.StartsWith( "i" ) && after.Length > 1 && char.IsDigit( after[1] ) ) && !after.StartsWith( "texture_" ) ) continue;
			string picture = file.EndsWith( ".dds.0", StringComparison.Ordinal ) ? file[..^2] : file.EndsWith( ".dds", StringComparison.Ordinal ) ? file : null;
			if ( picture is null ) continue;
			var head = ReadFile( file );
			if ( head is null || head.Length < 20 ) continue;
			long size = (long)BitConverter.ToUInt32( head, 12 ) * BitConverter.ToUInt32( head, 16 );
			if ( size > most ) { most = size; best = picture; }
		}
		return best is null ? null : LoadTexture( best, false );
	}

	/// <summary>
	/// A screen as the game's Monitor shader draws it: its picture glowing, wobbled, its colours pulled apart, interlaced and
	/// grainy as the material's values say, with the engine's own noise and grain pictures.
	/// </summary>
	Material CreateMonitor( XmlNode node, string key )
	{
		var says = node.Child( "PublicParams" );
		var picture = MapOf( node, "Diffuse", false ) ?? MoviePicture( node );
		var mask = MapOf( node, "Decal", false );
		var gloss = MapOf( node, "Specular", false );
		XmlNode laid = null;
		foreach ( var texture in node.Child( "Textures" )?.ChildrenNamed( "Texture" ) ?? Enumerable.Empty<XmlNode>() )
			if ( texture.Get( "Map", "" ).Equals( "Diffuse", StringComparison.OrdinalIgnoreCase ) ) laid = texture.Child( "TexMod" );
		int flags = node.GetInt( "MtlFlags", 0 );
		float opacity = Math.Clamp( node.GetFloat( "Opacity", 1f ), 0f, 1f );
		// The material's flags say it adds its light; a material less than whole is blended; else it covers what is behind.
		int blending = ( flags & 0x4 ) != 0 ? 2 : opacity < 0.995f ? 1 : 0;
		float Say( string name, float fallback ) => says?.GetFloat( name, fallback ) ?? fallback;
		Vector3 Linear( Color c ) => new( c.r, c.g, c.b );
		lock ( _createLock )
		{
			var screen = Material.Create( AssetPath( "materials/" + key ), "shaders/crytek/monitor.shader" );
			screen.SetFeature( "Blending", blending );
			screen.Set( "Blending", blending );
			screen.Set( "Color", picture ?? Texture.White );
			screen.Set( "Mask", mask ?? Texture.White );
			screen.Set( "Gloss", gloss ?? Texture.White );
			screen.Set( "Deform", LoadTexture( "shaders/engineassets/textures/perlinnoisenormal.dds", false ) ?? Texture.Black );
			screen.Set( "Grain", LoadTexture( "shaders/engineassets/screenspace/grain_bayer_mul.dds", false ) ?? Texture.Black );
			if ( laid is not null )
			{
				float across = laid.GetFloat( "TileU", 1f ), down = laid.GetFloat( "TileV", 1f );
				screen.Set( "Repeats", new Vector2( MathF.Abs( across ) < 0.001f ? 1f : across, MathF.Abs( down ) < 0.001f ? 1f : down ) );
			}
			screen.Set( "MaterialColor", Linear( ParseColor( node.Get( "Diffuse", "1,1,1" ) ) ) );
			screen.Set( "SpecularColor", Linear( ParseColor( node.Get( "Specular", "0,0,0" ) ) ) );
			screen.Set( "GlowAmount", node.GetFloat( "GlowAmount", 1f ) );
			screen.Set( "Opacity", opacity );
			screen.Set( "Smoothness", Math.Clamp( MathF.Log( MathF.Max( node.GetFloat( "Shininess", 10f ), 1f ) ) / MathF.Log( 255f ), 0f, 1f ) );
			screen.Set( "DeformAmount", Say( "DeformAmount", 0f ) );
			screen.Set( "DeformTilling", new Vector2( Say( "DeformTillingX", 1f ), Say( "DeformTillingY", 1f ) ) );
			screen.Set( "DeformFreq", Say( "DeformFreq", 0f ) );
			screen.Set( "InterlacingAmount", Say( "InterlacingAmount", 0f ) );
			screen.Set( "InterlacingTilling", Say( "InterlacingTilling", 0.25f ) );
			screen.Set( "VSyncFreq", Say( "VSyncFreq", 0f ) );
			screen.Set( "ChromaShift", Say( "ChromaShift", 0f ) );
			screen.Set( "GrainAmount", Say( "GrainAmount", 0f ) );
			screen.Set( "GrainTilling", Say( "GrainTilling", 0f ) );
			screen.Set( "GrainSaturation", Say( "GrainSaturation", 1f ) );
			screen.Set( "FresnelScale", Say( "FresnelScale", 1f ) );
			screen.Set( "FresnelPower", Say( "FresnelPower", 4f ) );
			screen.Set( "FresnelBias", Say( "FresnelBias", 1f ) );
			return screen;
		}
	}

	Material CreateMaterial( XmlNode node, string key )
	{
		string shader = node.Get( "Shader", "Illum" );
		ShaderUse.AddOrUpdate( shader, key, ( _, seen ) => seen.Length > 400 ? seen : seen + " | " + key );
		if ( shader.Equals( "Nodraw", StringComparison.OrdinalIgnoreCase ) ) return null;

		// Lenses and sight glass are drawn by shaders of the game's own that bend or mark what is seen through them:
		// here by the mount's own, with the pictures and values the game's material gives.
		if ( shader.Equals( "Scopes", StringComparison.OrdinalIgnoreCase ) ) return CreateSightGlass( node, key );
		if ( shader.Equals( "Specialeffects", StringComparison.OrdinalIgnoreCase ) ) return CreateLens( node, key );
		// Parts flagged as never drawn or as stand-ins for collision are left out whatever shader they name.
		// The collision flag alone does not hide a part the game draws: a few textured materials carry it too
		// (the alien docking anchors), and the game shows them. A stand-in has no picture of its own.
		int drawFlags = node.GetInt( "MtlFlags", 0 );
		bool pictured = node.Child( "Textures" )?.ChildrenNamed( "Texture" ).Any( x => x.Get( "Map", "" ) == "Diffuse" && !string.IsNullOrEmpty( x.Get( "File" ) ) ) == true;
		if ( ( drawFlags & 0x400 ) != 0 || ( ( drawFlags & 0x2000 ) != 0 && !pictured ) ) return null;
		// So are parts whose surface is the game's "never drawn" one, and pictureless collision stand-ins left unflagged
		// (the carrier's "collision_deck", the "nodraw" strips of its floors).
		if ( node.Get( "SurfaceType", "" ).Equals( "mat_nodraw", StringComparison.OrdinalIgnoreCase ) ) return null;
		if ( !pictured && node.Get( "Name", "" ).StartsWith( "collision", StringComparison.OrdinalIgnoreCase ) ) return null;
		if ( shader.Equals( "TemplBeamProc", StringComparison.OrdinalIgnoreCase ) ) return CreateBeam( node, key );
		// A weapon sight's glass is looked through from inside the sight's tube, where what lies behind it on the screen
		// is the tube itself: it stays a plain see-through sheet, as it was, rather than one that shows what is behind.
		bool sightGlass = key.Contains( "/weapons/attachments/", StringComparison.OrdinalIgnoreCase );
		if ( shader.Equals( "Glass", StringComparison.OrdinalIgnoreCase ) && !sightGlass && CreateGlass( node, key ) is { } clear ) return clear;
		if ( shader.Equals( "Monitor", StringComparison.OrdinalIgnoreCase ) && CreateMonitor( node, key ) is { } monitor ) return monitor;
		if ( shader.Equals( "Hologram", StringComparison.OrdinalIgnoreCase ) && CreateHologram( node, key ) is { } hologram ) return hologram;
		if ( shader.Equals( "Ice", StringComparison.OrdinalIgnoreCase ) && CreateIce( node, key ) is { } frozen ) return frozen;
		if ( shader.Equals( "Fx_outersphere", StringComparison.OrdinalIgnoreCase ) && CreateOuterSphere( node, key ) is { } shell ) return shell;
		if ( shader.Equals( "Liquid", StringComparison.OrdinalIgnoreCase ) && CreateLiquid( node, key ) is { } liquid ) return liquid;

		// Light beams are planes the game lights up with a shader of its own; drawn plainly they are white slabs.
		string materialName = node.Get( "Name", "" );
		if ( materialName.Contains( "lightbeam", StringComparison.OrdinalIgnoreCase ) ) return null;

		// A laser's beam is a strip the game lights with a shader of its own. Here it glows a plain red instead.
		if ( materialName.Equals( "laser", StringComparison.OrdinalIgnoreCase ) || materialName.Contains( "laser_beam", StringComparison.OrdinalIgnoreCase ) )
		{
			lock ( _createLock )
			{
				var beam = Material.Create( AssetPath( "materials/" + key ), "shaders/complex.shader" );
				beam.SetFeature( "F_TRANSLUCENT", 1 );
				beam.SetFeature( "F_ADDITIVE_BLEND", 1 );
				beam.SetFeature( "F_SELF_ILLUM", 1 );
				// The beam's own picture says where it is bright and where it fades to nothing; without one it is an even glow.
				Texture streak = null;
				foreach ( var texture in node.Child( "Textures" )?.ChildrenNamed( "Texture" ) ?? Enumerable.Empty<XmlNode>() )
					if ( texture.Get( "Map", "" ).Equals( "Diffuse", StringComparison.OrdinalIgnoreCase ) && ResolveTexture( texture.Get( "File" ) ) is { } found )
						streak = LoadTexture( found, false );
				beam.Set( "Color", streak ?? Texture.White );
				SetSurfaceDefaults( beam, null );
				Put( beam, "ColorTint", new Color( 1f, 0.08f, 0.05f ) );
				// With its own picture the beam fades by itself along its length and across it, so it can be drawn strongly;
				// without one it is an even slab and has to be kept faint.
				Put( beam, "OpacityScale", streak is null ? 0.1f : 1f );

				// The beam's picture is a thin, dim line, a fifth as solid as a surface at its brightest; what makes it
				// a beam is how strongly the material says it glows. The glow needs to be told where to shine: everywhere
				// the picture is, which the picture's own faintness then shapes.
				beam.Set( "SelfIllumMask", Texture.White );
				float shines = node.GetFloat( "GlowAmount", 3f );
				Put( beam, "SelfIllumScale", streak is null ? 0.5f : Math.Clamp( shines, 2f, 14f ) );
				return beam;
			}
		}

		string diffuse = null, bump = null, named = "", shine = null, fine = null, see = null;
		XmlNode laid = null, fineLaid = null;
		var textures = node.Child( "Textures" );
		if ( textures is not null )
		{
			foreach ( var texture in textures.ChildrenNamed( "Texture" ) )
			{
				string map = texture.Get( "Map", "" );
				if ( map.Equals( "Diffuse", StringComparison.OrdinalIgnoreCase ) ) { named = texture.Get( "File" ) ?? ""; diffuse = ResolveTexture( named ); }
				else if ( map.Equals( "Bumpmap", StringComparison.OrdinalIgnoreCase ) || map.Equals( "Normal", StringComparison.OrdinalIgnoreCase ) ) bump = ResolveTexture( texture.Get( "File" ) );
				else if ( map.Equals( "Specular", StringComparison.OrdinalIgnoreCase ) ) shine = ResolveTexture( texture.Get( "File" ) );
				else if ( map.Equals( "Opacity", StringComparison.OrdinalIgnoreCase ) ) see = ResolveTexture( texture.Get( "File" ) );
				else if ( map.Equals( "Detail", StringComparison.OrdinalIgnoreCase ) ) { fine = ResolveTexture( texture.Get( "File" ) ); fineLaid = texture.Child( "TexMod" ); }

				// How a picture is laid on: repeated, shifted, or kept moving.
				if ( map.Equals( "Diffuse", StringComparison.OrdinalIgnoreCase ) ) laid = texture.Child( "TexMod" );
			}
		}

		var color = diffuse is null ? null : LoadTexture( diffuse, false );

		// A screen showing a Flash movie: its picture stands for it, as on the game's monitors.
		if ( color is null && ( named.EndsWith( ".gfx", StringComparison.OrdinalIgnoreCase ) || named.EndsWith( ".swf", StringComparison.OrdinalIgnoreCase ) ) )
			color = MoviePicture( node );

		// Some materials keep what is solid and what is see-through in a picture apart from their colours.
		bool cutout = false;
		if ( see is not null && diffuse is not null && LoadCutout( diffuse, see ) is { } cut )
		{
			color = cut;
			cutout = true;
		}
		var normal = bump is null ? null : LoadTexture( bump, true );
		if ( color is null ) Unpictured[key] = $"shader {shader}; named '{named}'; found '{diffuse}'; colour {node.Get( "Diffuse" )}";

		float opacity = node.GetFloat( "Opacity", 1f );
		float alphaTest = node.GetFloat( "AlphaTest", 0f );

		// Markings are given an opacity a hair under one: not to dim them, but to have the see-through part of
		// their picture blended away. Anything that close to solid keeps its full strength where it is drawn.

		// Markings laid over a surface are blended in by the see-through part of their picture.
		bool overlay = node.Get( "StringGenMask", "" ).Contains( "%DECAL", StringComparison.OrdinalIgnoreCase );

		// A marking whose picture the installed game does not have is left off: without the picture there is nothing
		// to say where it is see-through, and it would be drawn as a solid patch of its colour.
		// The same goes for one whose picture is only a few points across: a stand-in the game was shipped with
		// in place of the real thing.
		if ( overlay && ( color is null || ( color.Width <= 8 && color.Height <= 8 ) ) ) return null;

		// A vehicle's bare metal is painted nearly black in its colours and gets its look from how it shines.
		// Nothing here mirrors the sky onto it, so what the shine picture would add in daylight is laid into the colours.
		if ( color is not null && shine is not null && shader.Equals( "Metal", StringComparison.OrdinalIgnoreCase )
			&& key.Contains( "/vehicles/", StringComparison.OrdinalIgnoreCase ) && LoadMetalPaint( diffuse, shine ) is { } painted )
			color = painted;

		// Parts flagged as never drawn or as stand-ins for collision are left out, whatever shader they name.
		int flags = node.GetInt( "MtlFlags", 0 );
		if ( ( flags & 0x400 ) != 0 || ( flags & 0x2000 ) != 0 ) return null;
		var tint = ParseColor( node.Get( "Diffuse" ) );

		// Beams of light, flares and the sky itself are drawn by the game in ways of its own; as plain surfaces they are slabs.
		if ( shader.StartsWith( "Lightbeam", StringComparison.OrdinalIgnoreCase ) || shader.StartsWith( "Light.", StringComparison.OrdinalIgnoreCase ) || shader.StartsWith( "Sky", StringComparison.OrdinalIgnoreCase ) ) return null;

		// Plants are made with the engine's own shader for them, which sways them in the wind and lets light through their leaves.
		bool plant = UsePlantShader && shader.Equals( "Vegetation", StringComparison.OrdinalIgnoreCase );
		bool ownPlant = plant && UseOwnShader && PlantsOnOwnShader;
		bool water = shader.StartsWith( "Water", StringComparison.OrdinalIgnoreCase ) || shader.Equals( "Liquid", StringComparison.OrdinalIgnoreCase );
		bool cloud = shader.Contains( "Cloud", StringComparison.OrdinalIgnoreCase ) || shader.Equals( "VolumeObject", StringComparison.OrdinalIgnoreCase );
		bool lightish = shader.Contains( "particles", StringComparison.OrdinalIgnoreCase ) || shader.Contains( "beam", StringComparison.OrdinalIgnoreCase ) || shader.Equals( "Hologram", StringComparison.OrdinalIgnoreCase )
			|| shader.Equals( "Muzzleflash", StringComparison.OrdinalIgnoreCase ) || shader.StartsWith( "Fx_", StringComparison.OrdinalIgnoreCase );
		bool screen = shader.Equals( "Monitor", StringComparison.OrdinalIgnoreCase );
		bool blurDisc = node.Get( "Name", "" ).Contains( "motion_blur", StringComparison.OrdinalIgnoreCase )
			|| named.Contains( "_blending", StringComparison.OrdinalIgnoreCase ) && key.Contains( "/vehicles/", StringComparison.OrdinalIgnoreCase );
		bool ice = shader.Equals( "Ice", StringComparison.OrdinalIgnoreCase );
		bool eye = shader.Contains( "Eye", StringComparison.OrdinalIgnoreCase );
		// A window the game draws with an ordinary shader rather than its glass one: a see-through sheet, tinted
		// as dark as its colour and mirroring as its file says, as a helicopter's canopy.
		bool window = !shader.Equals( "Glass", StringComparison.OrdinalIgnoreCase ) && opacity < 0.995f
			&& node.Get( "SurfaceType", "" ).Contains( "glass", StringComparison.OrdinalIgnoreCase );

		// Walls, rocks and the like whose material asks for the shading kept at the model's vertices are made with
		// this mount's own shader, which lays that shading on; the engine's stock one has no place for it.
		string asks = node.Get( "StringGenMask", "" );
		bool asksShade = asks.Contains( "%VERTCOLORS", StringComparison.OrdinalIgnoreCase );
		bool asksDepth = asks.Contains( "%PARALLAX_OCCLUSION_MAPPING", StringComparison.OrdinalIgnoreCase ) || asks.Contains( "%OFFSET_BUMP_MAPPING", StringComparison.OrdinalIgnoreCase ) || asks.Contains( "%OFFSETBUMPMAPPING", StringComparison.OrdinalIgnoreCase );
		// Some materials keep where they glow, or how smooth they are, in the fourth channel of their picture.
		bool glowByFourth = asks.Contains( "%ALPHAGLOW", StringComparison.OrdinalIgnoreCase );
		bool smoothByFourth = asks.Contains( "%GLOSS_DIFFUSEALPHA", StringComparison.OrdinalIgnoreCase );
		// For some materials the detail picture is not a pattern of light and dark but a small relief of its own.
		bool fineBumps = asks.Contains( "%DETAIL_BUMP_MAPPING", StringComparison.OrdinalIgnoreCase );
		// What the material says of how it answers light: stronger towards its edges, drawn out one way, soft as skin or cloth.
		var says = node.Child( "PublicParams" );
		bool ofSkin = shader.Equals( "Humanskin", StringComparison.OrdinalIgnoreCase ), ofCloth = shader.Equals( "Cloth", StringComparison.OrdinalIgnoreCase ), ofHair = shader.Equals( "Hair", StringComparison.OrdinalIgnoreCase );
		bool streaks = ofHair || asks.Contains( "%ANISO_SPECULAR", StringComparison.OrdinalIgnoreCase );
		bool edged = says is not null && ( says.GetFloat( "FresnelBias", 1f ) < 0.9f || says.GetFloat( "FresnelScale", 1f ) > 1.3f );
		// A suit that glows in a colour of its own has that from the engine's shader and stays on it.
		bool sparks = says is not null && says.Attributes.ContainsKey( "SparksColor" );
		// The thin layer laid over an eye (lashes and the wet line of the lid) stays on the engine's shader.
		bool overlaidEye = eye && asks.Contains( "%EYE_OVERLAY", StringComparison.OrdinalIgnoreCase );
		// The game's flag for a material that adds its light to what lies behind it (glows, holograms' edges, flashes).
		// Outside the effects the engine heeds it only for a material that is also less than whole: a solid one with
		// the flag (the suit's arms, snowy ground on rocks) is drawn as any other.
		bool addsLight = ( flags & 0x4 ) != 0 && ( opacity < 0.995f || key.StartsWith( "objects/effects", StringComparison.OrdinalIgnoreCase ) );
		bool shaded = UseOwnShader && ( eye || sparks || asksShade || asksDepth || glowByFourth || smoothByFourth || fineBumps || streaks || edged || ofSkin || ofCloth ) && !plant && !water && !cloud && !lightish
			&& !shader.Equals( "Glass", StringComparison.OrdinalIgnoreCase )
			&& !screen && !ice && !overlaidEye && !window && !addsLight
			&& ( OwnShaderEverywhere || key.StartsWith( "objects/library", StringComparison.OrdinalIgnoreCase ) || key.StartsWith( "objects/natural", StringComparison.OrdinalIgnoreCase ) || key.StartsWith( "materials/", StringComparison.OrdinalIgnoreCase ) );

		lock ( _createLock )
		{
			var material = Material.Create( AssetPath( "materials/" + key ), plant ? ( ownPlant ? "shaders/crytek/surface.shader" : "shaders/foliage.shader" ) : shaded && !blurDisc ? "shaders/crytek/surface.shader" : "shaders/complex.shader" );
			// Each of the game's shaders stands for a kind of stuff, and each kind is shown in its own way:
			// glass is seen through, leaves are cut out by their picture, cloth and skin are dull, metal gleams.
			bool glass = shader.Equals( "Glass", StringComparison.OrdinalIgnoreCase );
			bool leaves = shader.Equals( "Vegetation", StringComparison.OrdinalIgnoreCase );
			bool soft = shader.Equals( "Cloth", StringComparison.OrdinalIgnoreCase ) || shader.Equals( "Humanskin", StringComparison.OrdinalIgnoreCase ) || shader.Equals( "Hair", StringComparison.OrdinalIgnoreCase );

			if ( glass ) material.SetFeature( "F_TRANSLUCENT", 1 );
			// The layer over an eye is blended on by its picture (lashes and the wet line of the lid, empty elsewhere): cut
			// at the game's tiny threshold instead, its dark colour would cover the whole eye.
			else if ( alphaTest > 0f && !overlaidEye ) material.SetFeature( "F_ALPHA_TEST", 1 );
			else if ( opacity < 0.995f || overlay || cutout || overlaidEye ) material.SetFeature( "F_TRANSLUCENT", 1 );
			bool adds = addsLight && !plant && !glass;
			if ( adds )
			{
				material.SetFeature( "F_TRANSLUCENT", 1 );
				material.SetFeature( "F_ADDITIVE_BLEND", 1 );
			}

			material.Set( "Color", color ?? Texture.White );
			SetSurfaceDefaults( material, normal );

			// A rotor's blur disc: streaks in the picture's fourth channel, in the material's own (dark) colour. The game
			// fades it in by how fast the rotor turns, which the vehicle does here through the renderer's tint.
			if ( blurDisc )
			{
				material.SetFeature( "F_TRANSLUCENT", 1 );
				material.Set( "Roughness", Grey( 200 ) );
				Put( material, "ColorTint", new Color( Math.Max( tint.r, 0.06f ), Math.Max( tint.g, 0.06f ), Math.Max( tint.b, 0.06f ) ) );
				Put( material, "OpacityScale", 1f );
				// A disc is a single sheet the game draws from both sides: seen from below it would be missing.
				if ( ( flags & 0x2 ) != 0 ) material.SetFeature( "F_RENDER_BACKFACES", 1 );
				return material;
			}


			if ( shaded )
			{
				// The same things the stock shader is told, under this shader's own names for them.
				bool ofMetal = shader.Equals( "Metal", StringComparison.OrdinalIgnoreCase );
				float keen = Math.Clamp( node.GetFloat( "Shininess", 0f ) / 255f, 0f, 1f );
				bool yields = ofSkin || ofCloth || ofHair;
				if ( !ApplyShine( material, shine, node, yields ) )
					material.Set( "Roughness", yields ? Grey( 232 ) : Grey( (byte)Math.Clamp( 255f * ( 0.85f - keen * 0.6f - ( ofMetal ? 0.15f : 0f ) ), ofMetal ? 50f : 105f, 230f ) ) );
				// Painted and coated weapon parts only gleam a little, as they do on the stock shader.
				bool ofWeapon = key.Contains( "/weapons/", StringComparison.OrdinalIgnoreCase );
				var glint = ParseColor( node.Get( "Specular" ) );
				float mirrors = node.Get( "Specular" ) is null ? 0f : Math.Clamp( ( glint.r + glint.g + glint.b ) / 3f, 0f, 1f );
				// A vehicle's body is painted sheet metal: called metal by the game, but with nothing around to mirror
				// a true metal shows black, so it is given a painted finish that gleams a little.
				bool ofVehicle = key.Contains( "/vehicles/", StringComparison.OrdinalIgnoreCase );
				float likeMetal = yields ? 0f : ofVehicle ? ( ofMetal ? 0.6f : 0.1f ) : ofMetal ? 0.85f : ofWeapon ? Math.Clamp( 0.12f + mirrors * 0.3f, 0f, 0.42f ) : 0f;

				// What the material says mirrors its surroundings is made smooth enough to show them, by as much as it says.
				if ( !yields && asks.Contains( "%ENVIRONMENT_MAP", StringComparison.OrdinalIgnoreCase ) )
				{
					float mirror = Math.Clamp( says?.GetFloat( "EnvMapAmount", says.GetFloat( "ReflectionAmount", 0.5f ) ) ?? 0.5f, 0.1f, 1f );
					likeMetal = MathF.Max( likeMetal, 0.15f + 0.35f * mirror );
					if ( shine is null ) material.Set( "Roughness", Grey( (byte)( 150f - 95f * mirror ) ) );
				}
				material.Set( "Metalness", likeMetal );

				ApplyEdge( material, says );
				if ( asks.Contains( "%ALPHAMASK_DETAILMAP", StringComparison.OrdinalIgnoreCase ) ) material.Set( "DetailByFourth", 1f );
				if ( streaks || ofSkin || ofCloth )
				{
					material.SetFeature( "OwnLight", 1 );
					material.Set( "OwnLight", true );
					if ( streaks )
					{
						material.Set( "Streak", ofHair ? 1f : 0.7f );
						material.Set( "StreakShape", ofHair ? 0.15f : Math.Clamp( says?.GetFloat( "AnisotropicShape", 0.25f ) ?? 0.25f, 0.05f, 0.95f ) );
						if ( ofHair ) material.Set( "StreakLift", Math.Clamp( says?.GetFloat( "PrimarySpecShift", 0f ) ?? 0f, -0.5f, 0.5f ) );
					}
					if ( ofSkin ) material.Set( "SkinSoft", 0.5f );

					// The suit's sparks: the shader draws them as the game does, with the material file's own values as
					// they stand. Only where the material asks for the suit's effects, as in the game.
					if ( sparks && asks.Contains( "%NANOSUIT_EFFECTS", StringComparison.OrdinalIgnoreCase ) )
					{
						var glow = ParseColor( says.Get( "SparksColor" ) );
						float strong = says.GetFloat( "SparksMultiplier", 0f );
						float sharp = says.GetFloat( "SparksPow", 0f );
						if ( strong > 0.0001f && sharp > 0.0001f && glow.r + glow.g + glow.b > 0.001f )
						{
							material.Set( "SparksColor", new Vector3( glow.r, glow.g, glow.b ) );
							material.Set( "SparksMultiplier", strong );
							material.Set( "SparksPow", sharp );
							material.Set( "SparksPhase", says.GetFloat( "SparksPhase", 0f ) );
							material.Set( "SparksFrequency", says.GetFloat( "SparksFrequency", 0f ) );
							material.Set( "SparksEdgeBase", says.GetFloat( "FresnelBias", 1f ) );
							material.Set( "SparksEdgeGain", says.GetFloat( "FresnelScale", 1f ) );
							material.Set( "SparksEdgePower", Math.Clamp( says.GetFloat( "FresnelPower", 2f ), 0.5f, 8f ) );
						}
					}
					if ( ofCloth && says is not null )
					{
						material.Set( "Nap", Math.Clamp( says.GetFloat( "FuzzynessStrength", 1f ) * 0.3f, 0f, 1f ) );
						material.Set( "NapPower", Math.Clamp( 1f + says.GetFloat( "FuzzynessSmoothness", 2f ), 1.5f, 6f ) );
					}
				}

				var hue = color is null ? tint : new Color( Math.Clamp( tint.r, 0.5f, 1f ), Math.Clamp( tint.g, 0.5f, 1f ), Math.Clamp( tint.b, 0.5f, 1f ) );

				// An eye: wet and smooth over all of it. Its iris is painted grey and coloured as its file says.
				if ( eye )
				{
					bool iris = asks.Contains( "%IRIS", StringComparison.OrdinalIgnoreCase ) && !asks.Contains( "%IRIS_PARALAX", StringComparison.OrdinalIgnoreCase );
					// The iris lies under the clear front of the eye, which does the shining: the iris itself is dull.
					material.Set( "Roughness", Grey( (byte)( iris ? 240 : 30 ) ) );
					material.Set( "Metalness", 0f );
					var irisHue = ParseColor( says?.Get( "IrisColor" ) );
					float most = MathF.Max( irisHue.r, MathF.Max( irisHue.g, irisHue.b ) );
					if ( iris && most > 0.01f )
					{
						// Kept dark if the file has it dark, but never so dark the pattern of the iris is lost.
						float lift = Math.Clamp( most * 1.5f, 0.2f, 1f ) / most;
						hue = new Color( irisHue.r * lift, irisHue.g * lift, irisHue.b * lift );
					}
				}
				// Hair is painted pale, and its file gives the colour it is dyed.
				if ( ofHair && says?.Get( "HairColor" ) is { Length: > 0 } dyed ) hue = ParseColor( dyed );
				material.Set( "TintColor", new Vector3( hue.r, hue.g, hue.b ) );
				material.Set( "VertexShade", asksShade ? 1f : 0f );

				if ( laid is not null && laid.Attributes.Count > 0 )
				{
					float across = laid.GetFloat( "TileU", 1f ), down = laid.GetFloat( "TileV", 1f );
					material.Set( "Repeats", new Vector2( MathF.Abs( across ) < 0.001f ? 1f : across, MathF.Abs( down ) < 0.001f ? 1f : down ) );
					material.Set( "Shift", new Vector2( laid.GetFloat( "OffsetU", 0f ), laid.GetFloat( "OffsetV", 0f ) ) );
					material.Set( "Slide", new Vector2( laid.GetInt( "TexMod_UOscillatorType", 0 ) == 1 ? laid.GetFloat( "TexMod_UOscillatorRate", 0f ) : 0f, laid.GetInt( "TexMod_VOscillatorType", 0 ) == 1 ? laid.GetFloat( "TexMod_VOscillatorRate", 0f ) : 0f ) );
				}

				// A detail picture that is a relief goes on as fine bumps, at the repeat and strength the material gives,
				// and never as colour: laid on as colour it would stain the surface the blue of a relief picture.
				var fineRelief = fineBumps && fine is not null ? LoadTexture( fine, true ) : null;
				material.Set( "DetailNormal", fineRelief ?? _flatNormal );
				if ( fineRelief is not null )
				{
					var told = node.Child( "PublicParams" );
					float bumpAcross = told?.GetFloat( "DetailBumpTillingU", 4f ) ?? 4f, bumpDown = told?.GetFloat( "DetailBumpTillingV", 4f ) ?? 4f;
					material.Set( "FineBumpRepeats", new Vector2( MathF.Abs( bumpAcross ) < 0.001f ? 1f : bumpAcross, MathF.Abs( bumpDown ) < 0.001f ? 1f : bumpDown ) );
					material.Set( "FineBumpStrength", Math.Clamp( ( told?.GetFloat( "DetailBumpScale", 1f ) ?? 1f ) * 0.6f, 0f, 1.6f ) );
				}

				var pattern = fine is null || fineBumps ? null : LoadTexture( fine, false );
				material.Set( "Detail", pattern ?? Grey( 128 ) );
				if ( pattern is not null )
				{
					float fineAcross = fineLaid?.GetFloat( "TileU", 1f ) ?? 1f, fineDown = fineLaid?.GetFloat( "TileV", 1f ) ?? 1f;
					material.Set( "DetailRepeats", new Vector2( MathF.Abs( fineAcross ) < 0.001f ? 1f : fineAcross, MathF.Abs( fineDown ) < 0.001f ? 1f : fineDown ) );
					material.Set( "DetailStrength", Math.Clamp( node.Child( "PublicParams" )?.GetFloat( "DetailTextureStrength", 0.5f ) ?? 0.5f, 0.15f, 0.8f ) );
				}

				float lit = node.GetFloat( "GlowAmount", 0f );
				// A weapon's part glows only where its picture's fourth channel says (its options ask for that by
				// %ALPHAGLOW); a glow amount on a part that does not ask for it lights nothing of the part as a whole,
				// and lit all over the part would stand out pale against the weapon it is fitted to.
				if ( !glowByFourth && key.Contains( "/weapons/", StringComparison.OrdinalIgnoreCase ) ) lit = 0f;
				if ( lit >= 0.05f ) material.Set( "GlowStrength", 0.6f + Math.Clamp( lit, 0f, 1f ) * 1.4f );

				// A picture whose fourth channel marks the glowing parts glows only there; one whose fourth channel
				// marks the smooth parts is smoothed by it. Such a picture's fourth channel is not how solid it is.
				if ( glowByFourth )
				{
					material.Set( "GlowByFourth", 1f );
					if ( lit < 0.05f ) material.Set( "GlowStrength", 1.5f );
				}

				if ( smoothByFourth ) material.Set( "SmoothByFourth", 1f );

				// Cut out by its picture, seen through, or drawn from both sides: this shader's switches go by their own names.
				if ( alphaTest > 0f )
				{
					material.SetFeature( "CutOut", 1 );
					material.Set( "CutOut", true );
					material.Set( "CutAt", Math.Clamp( alphaTest, 0.01f, 0.99f ) );
				}
				else if ( opacity < 0.995f || overlay || cutout )
				{
					material.SetFeature( "SeeThrough", 1 );
					material.Set( "SeeThrough", true );
					material.Set( "Solidity", opacity < 0.995f ? MathF.Max( opacity, 0.9f ) : 1f );
				}

				if ( ( flags & 0x2 ) != 0 )
				{
					material.SetFeature( "BothSides", 1 );
					material.Set( "BothSides", true );
				}

				// Depth: the game's files say how deep; how high each point stands is taken from how bright the picture is
				// there, which holds for planks, bricks and stones, whose gaps are dark.
				var stands = asksDepth && diffuse is not null ? LoadHeight( diffuse, bump ) : null;
				material.Set( "Height", stands ?? Grey( 255 ) );
				if ( stands is not null )
				{
					var said = node.Child( "PublicParams" );
					float deep = said?.GetFloat( "PomDisplacement", said.GetFloat( "ObmDisplacement", said.GetFloat( "BumpOffset", 0.02f ) ) ) ?? 0.02f;
					material.Set( "Depth", Math.Clamp( MathF.Abs( deep ), 0.006f, 0.035f ) );
					material.Set( "SelfShade", Math.Clamp( ( said?.GetFloat( "SelfShadowStrength", said.GetFloat( "ObmSelfShadowStrength", 3f ) ) ?? 3f ) * 0.2f, 0f, 0.85f ) );
				}
				return material;
			}

			if ( plant && ownPlant )
			{
				// Plants on the mount's own shader: it sways them by the clock alone, where the engine's plant shader
				// waits for a wind that nothing in a scene sets, and it lets light through their leaves.
				bool leaf = asks.Contains( "%LEAVES", StringComparison.OrdinalIgnoreCase ) || asks.Contains( "%GRASS", StringComparison.OrdinalIgnoreCase ) || alphaTest > 0f;
				material.Set( "Roughness", Grey( 205 ) );
				material.Set( "Metalness", 0f );
				material.Set( "Detail", Grey( 128 ) );
				material.Set( "Height", Grey( 255 ) );
				material.Set( "DetailNormal", _flatNormal );
				material.Set( "VertexShade", 0f );

				var leafHue = color is null ? tint : new Color( Math.Clamp( tint.r, 0.5f, 1f ), Math.Clamp( tint.g, 0.5f, 1f ), Math.Clamp( tint.b, 0.5f, 1f ) );
				material.Set( "TintColor", new Vector3( leafHue.r, leafHue.g, leafHue.b ) );

				if ( alphaTest > 0f )
				{
					// The surround of the leaves is made truly empty first, so the cut is clean at any distance.
					if ( diffuse is not null && LoadLeafPicture( diffuse, alphaTest ) is { } cleanLeaves ) material.Set( "Color", cleanLeaves );
					material.SetFeature( "CutOut", 1 );
					material.Set( "CutOut", true );
					material.Set( "CutAt", 0.3f );
				}

				if ( leaf )
				{
					material.SetFeature( "BothSides", 1 );
					material.Set( "BothSides", true );

					// No light is passed through the leaves: tried on a level's trees, even a little of what the engine
					// offers for that lays a milky haze over a whole crown, and half of it turns the crown white.
					material.Set( "LightThrough", 0f );

					// Instead each light adds what comes through from behind a leaf, in the colour and strength its file gives.
					var behind = ParseColor( says?.Get( "BackDiffuse" ) );
					float passes = LeafLight * Math.Clamp( says?.GetFloat( "BackDiffuseMultiplier", 0f ) ?? 0f, 0f, 1.5f );
					if ( passes > 0.01f && MathF.Max( behind.r, MathF.Max( behind.g, behind.b ) ) > 0.01f )
					{
						material.SetFeature( "OwnLight", 1 );
						material.Set( "OwnLight", true );
						material.Set( "BehindColor", new Vector3( behind.r, behind.g, behind.b ) * passes );
						material.Set( "BehindFacing", Math.Clamp( says.GetFloat( "BackViewDep", 0.5f ), 0f, 1f ) );
					}
				}

				ApplyEdge( material, says );
				if ( asks.Contains( "%DETAIL_BENDING", StringComparison.OrdinalIgnoreCase ) && says is not null )
				{
					material.Set( "Flutter", PlantSway * Math.Clamp( MathF.Abs( says.GetFloat( "bendDetailLeafAmplitude", 0f ) ), 0f, 0.5f ) * 4.5f );
					material.Set( "Bob", PlantSway * Math.Clamp( MathF.Abs( says.GetFloat( "bendDetailBranchAmplitude", 0f ) ), 0f, 0.5f ) * 9f );
					material.Set( "BendPace", Math.Clamp( 0.6f + says.GetFloat( "bendDetailFrequency", 0.5f ) * 0.8f, 0.6f, 2.5f ) );
				}
				material.Set( "ShadeByFourth", Math.Clamp( says?.GetFloat( "VertexAOMultiplier", 0f ) ?? 0f, 0f, 1f ) );

				// Every part of a plant leans alike for its height, so trunk, branches and leaves stay together.
				material.Set( "Sway", PlantSway );
				material.Set( "SwayPace", 0.8f );
				material.Set( "ShineEnds", 3000f );
				return material;
			}

			if ( plant )
			{
				// Roughness, metal and shade in one picture, as that shader wants them: rough, not metal, unshaded.
				_plantSurface ??= Solid( AssetPath( "materials/plant_surface" ), 205, 0, 255 );
				material.Set( "Rma", _plantSurface );
				bool leafy = node.Get( "StringGenMask", "" ).Contains( "%LEAVES", StringComparison.OrdinalIgnoreCase ) || node.Get( "StringGenMask", "" ).Contains( "%GRASS", StringComparison.OrdinalIgnoreCase ) || alphaTest > 0f;
				if ( leafy ) material.SetFeature( "F_RENDER_BACKFACES", 1 );
				if ( leafy ) material.SetFeature( "F_TRANSMISSIVE", 1 );

				// The whole plant leans with the wind from its foot up, more the higher it reaches.
				material.SetFeature( "F_FOLIAGE_ANIMATION", 2 );
				Put( material, "SwayStrength", 2.5f );
				Put( material, "SwaySpeed", 0.8f );
				Put( material, "TransmissionScale", 1.2f );
				Put( material, "MinRoughness", 0.6f );
				if ( alphaTest > 0f )
				{
					// This shader cuts lower the further off a plant is, to keep distant crowns full. The game's leaf pictures
					// are not empty around the leaves, only faint, and a lower cut turns each sheet of leaves into a solid shape.
					// So the picture is given a see-through part that is truly empty below the material's own cut, and the
					// distances at which the cut is lowered are pushed out as far as they go.
					if ( diffuse is not null && LoadLeafPicture( diffuse, alphaTest ) is { } cutLeaves ) material.Set( "Color", cutLeaves );
					Put( material, "AlphaTestReference", 0.35f );
					Put( material, "AlphaDistanceStart", 5000f );
					Put( material, "AlphaDistanceEnd", 10000f );
				}
				var green = color is null ? tint : new Color( Math.Clamp( tint.r, 0.5f, 1f ), Math.Clamp( tint.g, 0.5f, 1f ), Math.Clamp( tint.b, 0.5f, 1f ) );
				material.Set( "TintColor", green );
				material.Set( "g_flTintColor", green );
				return material;
			}

			if ( water || cloud || lightish )
			{
				// Water is seen through and smooth; cloud is soft and lit by itself; beams and sparks add their light to what is behind them.
				material.SetFeature( "F_TRANSLUCENT", 1 );
				if ( lightish ) material.SetFeature( "F_ADDITIVE_BLEND", 1 );
				if ( cloud || lightish )
				{
					material.SetFeature( "F_SELF_ILLUM", 1 );
					material.Set( "SelfIllumMask", Grey( (byte)( lightish ? 220 : 110 ) ) );
					Put( material, "SelfIllumScale", lightish ? 1.5f : 0.6f );
				}
				material.Set( "Roughness", Grey( (byte)( water ? 24 : 230 ) ) );
				Put( material, "ColorTint", color is null ? tint : Color.White );
				Put( material, "OpacityScale", water ? Math.Clamp( opacity < 0.995f ? opacity : 0.55f, 0.25f, 0.8f ) : Math.Clamp( opacity, 0.3f, 1f ) );
				ApplyLaying( material, laid );
				return material;
			}

			if ( glass )
			{
				// Glass keeps whatever colour it has and lets the rest through; smooth, so it catches the light.
				material.Set( "Roughness", Grey( 32 ) );
				Put( material, "ColorTint", color is null ? tint : new Color( Math.Clamp( tint.r, 0.5f, 1f ), Math.Clamp( tint.g, 0.5f, 1f ), Math.Clamp( tint.b, 0.5f, 1f ) ) );
				Put( material, "OpacityScale", Math.Clamp( opacity < 0.995f ? opacity : 0.4f, 0.2f, 0.75f ) );
				return material;
			}

			if ( window )
			{
				var canopy = node.Child( "PublicParams" );
				float smooth = Math.Clamp( canopy?.GetFloat( "Glossiness", 0.9f ) ?? 0.9f, 0f, 1f );
				float mirror = Math.Clamp( canopy?.GetFloat( "ReflectionAmount", 0.5f ) ?? 0.5f, 0f, 1f );
				material.SetFeature( "F_TRANSLUCENT", 1 );
				material.Set( "Color", Texture.White );
				material.Set( "Roughness", Grey( (byte)( 10 + 60 * ( 1f - smooth ) ) ) );
				Put( material, "Metalness", 0.2f + 0.5f * mirror );
				Put( material, "ColorTint", tint );
				Put( material, "OpacityScale", Math.Clamp( opacity, 0.25f, 0.9f ) );
				return material;
			}

			if ( soft ) material.Set( "Roughness", Grey( 232 ) );
			if ( ice ) material.Set( "Roughness", Grey( 40 ) );
			if ( eye ) material.Set( "Roughness", Grey( 28 ) );
			if ( screen )
			{
				material.SetFeature( "F_SELF_ILLUM", 1 );
				material.Set( "SelfIllumMask", Grey( 200 ) );
				Put( material, "SelfIllumScale", 1.2f );
			}

			ApplyLaying( material, laid );
			bool shaped = ApplyShine( material, shine, node, soft );
			// The engine's own shader has no place here for a relief as detail; it is left off rather than laid on as colour.
			if ( !fineBumps ) ApplyFineDetail( material, fine, fineLaid, node );
			ApplyGlow( material, node, color is not null );

			// Some materials say they glow in a colour of their own; here that is a faint even glow in that colour.
			var extras = node.Child( "PublicParams" );
			if ( extras is not null && extras.Attributes.ContainsKey( "SparksColor" ) )
			{
				var glow = ParseColor( extras.Get( "SparksColor" ) );
				float brightest = MathF.Max( glow.r, MathF.Max( glow.g, glow.b ) );
				if ( brightest > 0.02f )
				{
					material.SetFeature( "F_SELF_ILLUM", 1 );
					material.Set( "SelfIllumMask", Grey( 72 ) );
					Put( material, "SelfIllumTint", new Color( glow.r / brightest, glow.g / brightest, glow.b / brightest ) );
					Put( material, "SelfIllumScale", Math.Clamp( 0.4f + extras.GetFloat( "SparksMultiplier", 5f ) * 0.04f, 0.4f, 1.4f ) );
				}
			}

			// How much like metal a surface is comes from what the game's material says of it: its shader,
			// how strongly it reflects and how tight its highlight is.
			var gleam = ParseColor( node.Get( "Specular" ) );
			float reflects = node.Get( "Specular" ) is null ? 0f : Math.Clamp( ( gleam.r + gleam.g + gleam.b ) / 3f, 0f, 1f );
			float tight = Math.Clamp( node.GetFloat( "Shininess", 0f ) / 255f, 0f, 1f );
			bool metal = shader.Equals( "Metal", StringComparison.OrdinalIgnoreCase );
			bool weapon = key.Contains( "/weapons/", StringComparison.OrdinalIgnoreCase );

			// Painted and coated weapon parts only gleam a little; a mirror finish is for what the game calls metal outright.
			// A vehicle's body is painted sheet metal: called metal by the game, but with nothing around to mirror
			// a true metal shows black, so it is given a painted finish that gleams a little.
			bool vehicle = key.Contains( "/vehicles/", StringComparison.OrdinalIgnoreCase );
			float metalness = vehicle ? ( metal ? 0.6f : 0.1f ) : metal ? 0.85f : weapon ? Math.Clamp( 0.12f + reflects * 0.3f, 0f, 0.42f ) : 0f;
			if ( !soft && !leaves && ( metalness > 0f || tight > 0.05f ) )
			{
				Put( material, "Metalness", metalness );
				byte rough = (byte)Math.Clamp( 255f * ( 0.85f - tight * 0.6f - ( metal ? 0.15f : weapon ? 0.05f : 0f ) ), metal ? 50f : 105f, 230f );
				// A picture of where the thing shines says more than one evenness for the whole of it.
				if ( !shaped ) material.Set( "Roughness", Grey( rough ) );
			}

			// What the material says mirrors its surroundings is made smooth enough to show them, by as much as it says.
			if ( !soft && !leaves && node.Get( "StringGenMask", "" ).Contains( "%ENVIRONMENT_MAP", StringComparison.OrdinalIgnoreCase ) )
			{
				float mirror = Math.Clamp( extras?.GetFloat( "EnvMapAmount", extras.GetFloat( "ReflectionAmount", 0.5f ) ) ?? 0.5f, 0.1f, 1f );
				Put( material, "Metalness", MathF.Max( metalness, 0.15f + 0.35f * mirror ) );
				if ( !shaped ) material.Set( "Roughness", Grey( (byte)( 150f - 95f * mirror ) ) );
			}

			// Without a texture the material's own colour is all there is to see.
			// With a texture the colour still counts: the game multiplies the two, which is what keeps its leaves
			// from glowing a brighter green than they were painted.
			if ( color is null ) Put( material, "ColorTint", tint );
			else if ( tint.r < 0.98f || tint.g < 0.98f || tint.b < 0.98f )
				Put( material, "ColorTint", new Color( Math.Clamp( tint.r, 0.5f, 1f ), Math.Clamp( tint.g, 0.5f, 1f ), Math.Clamp( tint.b, 0.5f, 1f ) ) );
			if ( alphaTest > 0f && !overlaidEye ) Put( material, "AlphaTestReference", alphaTest );

			// Leaves are single sheets seen from both sides, and so is anything the game marks as two sided:
			// drawn from the front only, a crown seen from below is half missing.
			bool sheet = ( flags & 0x2 ) != 0 || node.Get( "StringGenMask", "" ).Contains( "%LEAVES", StringComparison.OrdinalIgnoreCase );
			if ( sheet ) material.SetFeature( "F_RENDER_BACKFACES", 1 );
			if ( adds ) Put( material, "OpacityScale", Math.Clamp( opacity, 0f, 1f ) );
			else if ( opacity < 0.995f ) Put( material, "OpacityScale", MathF.Max( opacity, 0.9f ) );
			return material;
		}
	}

	/// <summary>Materials that ended up with no picture, and what their files said: for finding out why something shows white.</summary>
	public readonly ConcurrentDictionary<string, string> Unpictured = new();

	/// <summary>Which of the game's shaders the materials seen so far ask for, with a few of the materials that do.</summary>
	public readonly ConcurrentDictionary<string, string> ShaderUse = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>
	/// Lay the picture on as the material says: so many repeats each way, shifted so far, and for the ones
	/// the game keeps sliding, sliding at the rate it gives. Call with the creation lock held.
	/// </summary>
	static void ApplyLaying( Material material, XmlNode laid )
	{
		if ( laid is null || laid.Attributes.Count == 0 ) return;

		float across = laid.GetFloat( "TileU", 1f ), down = laid.GetFloat( "TileV", 1f );
		if ( MathF.Abs( across ) < 0.001f ) across = 1f;
		if ( MathF.Abs( down ) < 0.001f ) down = 1f;
		if ( across != 1f || down != 1f ) Put( material, "TexCoordScale", new Vector2( across, down ) );

		float shiftU = laid.GetFloat( "OffsetU", 0f ), shiftV = laid.GetFloat( "OffsetV", 0f );
		if ( shiftU != 0f || shiftV != 0f ) Put( material, "TexCoordOffset", new Vector2( shiftU, shiftV ) );

		// The game has several ways of moving a picture; the steady slide is the one that carries over as it is.
		float slideU = laid.GetInt( "TexMod_UOscillatorType", 0 ) == 1 ? laid.GetFloat( "TexMod_UOscillatorRate", 0f ) : 0f;
		float slideV = laid.GetInt( "TexMod_VOscillatorType", 0 ) == 1 ? laid.GetFloat( "TexMod_VOscillatorRate", 0f ) : 0f;
		if ( slideU != 0f || slideV != 0f ) Put( material, "TexCoordScrollSpeed", new Vector2( slideU, slideV ) );
	}

	/// <summary>How strongly the material shines seen straight on and how much more towards its edges. Call with the creation lock held.</summary>
	static void ApplyEdge( Material material, XmlNode says )
	{
		if ( says is null || !says.Attributes.ContainsKey( "FresnelScale" ) ) return;
		material.Set( "EdgeBase", Math.Clamp( says.GetFloat( "FresnelBias", 1f ), 0f, 1.5f ) );
		material.Set( "EdgeGain", Math.Clamp( says.GetFloat( "FresnelScale", 1f ), 0f, 8f ) );
		material.Set( "EdgePower", Math.Clamp( says.GetFloat( "FresnelPower", says.GetFloat( "FresnelPow", 4f ) ), 0.5f, 8f ) );
	}

	/// <summary>How much of the light its file gives comes through a leaf from behind: none at 0, all of it at 1.</summary>
	public static float LeafLight { get; set; } = 1f;

	readonly ConcurrentDictionary<string, Texture> _shines = new();

	/// <summary>
	/// Where the material's own picture of its shine is bright the surface is made smooth, where it is dark, rough.
	/// False when the material has no such picture. Call with the creation lock held.
	/// </summary>
	bool ApplyShine( Material material, string shine, XmlNode node, bool soft )
	{
		if ( shine is null ) return false;

		// Some materials keep how smooth they are apart from how bright they shine, in the picture's fourth channel.
		bool apart = node.Get( "StringGenMask", "" ).Contains( "%SPECULARPOW_GLOSSALPHA", StringComparison.OrdinalIgnoreCase );
		var rough = _shines.GetOrAdd( $"{shine}#{( apart ? 1 : 0 )}#{( soft ? 1 : 0 )}", _ =>
		{
			try
			{
				var rgba = DecodePixels( shine, false, out int width, out int height );
				if ( rgba is null || width == 0 || height == 0 ) return null;

				// A picture said to keep the smoothness in its fourth channel that has nothing there (stored without
				// one, so read as full everywhere) would make the whole surface a mirror: its shine is read as usual.
				bool kept = apart;
				if ( kept )
				{
					kept = false;
					for ( int i = 3; i < rgba.Length; i += 4 ) if ( rgba[i] < 250 ) { kept = true; break; }
				}

				var pixels = new byte[rgba.Length];
				for ( int i = 0; i < rgba.Length; i += 4 )
				{
					float bright = kept ? rgba[i + 3] : MathF.Max( rgba[i], MathF.Max( rgba[i + 1], rgba[i + 2] ) );
					float level = 238f - bright * ( soft ? 0.35f : 0.6f );
					byte grey = (byte)Math.Clamp( level, 70f, 240f );
					pixels[i] = pixels[i + 1] = pixels[i + 2] = grey;
					pixels[i + 3] = 255;
				}

				return Texture.Create( width, height, ImageFormat.RGBA8888 ).WithName( AssetPath( "shine/" + shine + ( apart ? "_a" : "" ) + ( soft ? "_s" : "" ) ) ).WithData( pixels ).WithMips().Finish();
			}
			catch ( Exception )
			{
				return null;
			}
		} );

		if ( rough is null ) return false;
		material.Set( "Roughness", rough );
		return true;
	}

	/// <summary>
	/// The fine pattern some materials repeat many times over their main picture, to keep them from going
	/// smooth close up. Call with the creation lock held.
	/// </summary>
	void ApplyFineDetail( Material material, string fine, XmlNode laid, XmlNode node )
	{
		if ( fine is null ) return;

		var pattern = LoadTexture( fine, false );
		if ( pattern is null ) return;

		float across = laid?.GetFloat( "TileU", 1f ) ?? 1f, down = laid?.GetFloat( "TileV", 1f ) ?? 1f;
		if ( MathF.Abs( across ) < 0.001f ) across = 1f;
		if ( MathF.Abs( down ) < 0.001f ) down = 1f;
		float strength = node.Child( "PublicParams" )?.GetFloat( "DetailTextureStrength", 0.5f ) ?? 0.5f;

		material.SetFeature( "F_DETAIL_TEXTURE", 1 );
		material.Set( "Detail", pattern );
		material.Set( "g_tDetail", pattern );
		material.Set( "TextureDetail", pattern );
		material.Set( "DetailMask", Texture.White );
		material.Set( "g_tDetailMask", Texture.White );
		material.Set( "TextureDetailMask", Texture.White );
		Put( material, "DetailBlendFactor", Math.Clamp( strength, 0.15f, 0.8f ) );
		Put( material, "DetailBlendToFull", 0f );
		Put( material, "DetailTexCoordScale", new Vector2( across, down ) );
	}

	/// <summary>
	/// What the material says glows by itself is lit from within: lamps, screens, signs. Call with the creation lock held.
	/// </summary>
	void ApplyGlow( Material material, XmlNode node, bool pictured )
	{
		float amount = node.GetFloat( "GlowAmount", 0f );
		var own = ParseColor( node.Get( "Emissive" ) );
		bool lit = node.Get( "Emissive" ) is not null && MathF.Max( own.r, MathF.Max( own.g, own.b ) ) > 0.15f;
		if ( amount < 0.05f && !lit ) return;

		// A glow given as an amount lights the picture as it is; one given as a colour lights it in that colour.
		float strength = Math.Clamp( MathF.Max( amount, lit ? MathF.Max( own.r, MathF.Max( own.g, own.b ) ) : 0f ), 0.1f, 1f );
		material.SetFeature( "F_SELF_ILLUM", 1 );
		material.Set( "SelfIllumMask", Grey( (byte)( 60f + strength * 190f ) ) );
		if ( lit && amount < 0.05f && pictured ) Put( material, "SelfIllumTint", new Color( own.r, own.g, own.b ) );
		Put( material, "SelfIllumScale", 0.6f + strength * 1.4f );
	}

	/// <summary>
	/// A material's colours with its separate picture of what is solid laid in as their see-through part.
	/// Null when either can't be read.
	/// </summary>
	/// <summary>
	/// The colours of a dark metal with the light its shine picture says it throws back added to them, where the
	/// colours on their own are too dark to show anything. Null when they are bright enough as they are.
	/// </summary>
	Texture LoadMetalPaint( string colours, string shine )
	{
		return _shines.GetOrAdd( $"metalpaint:{colours}:{shine}", _ =>
		{
			try
			{
				var rgba = DecodePixels( colours, false, out int width, out int height );
				var lit = DecodePixels( shine, false, out int litWidth, out int litHeight );
				if ( rgba is null || lit is null || width == 0 || height == 0 || litWidth == 0 || litHeight == 0 ) return null;

				long sum = 0;
				for ( int i = 0; i < rgba.Length; i += 16 ) sum += rgba[i] + rgba[i + 1] + rgba[i + 2];
				float mean = sum / ( rgba.Length / 16f * 3f );
				if ( mean > 48f ) return null;

				var pixels = new byte[rgba.Length];
				for ( int y = 0; y < height; y++ )
				{
					int ly = y * litHeight / height;
					for ( int x = 0; x < width; x++ )
					{
						int at = ( y * width + x ) * 4, from = ( ly * litWidth + x * litWidth / width ) * 4;
						pixels[at] = (byte)Math.Min( rgba[at] + lit[from] * 0.5f, 255f );
						pixels[at + 1] = (byte)Math.Min( rgba[at + 1] + lit[from + 1] * 0.5f, 255f );
						pixels[at + 2] = (byte)Math.Min( rgba[at + 2] + lit[from + 2] * 0.5f, 255f );
						pixels[at + 3] = rgba[at + 3];
					}
				}

				return Texture.Create( width, height, ImageFormat.RGBA8888 ).WithName( AssetPath( "metalpaint/" + colours ) ).WithData( pixels ).WithMips().Finish();
			}
			catch ( Exception )
			{
				return null;
			}
		} );
	}

	Texture LoadCutout( string colours, string solid )
	{
		return _shines.GetOrAdd( $"cut:{colours}:{solid}", _ =>
		{
			try
			{
				var rgba = DecodePixels( colours, false, out int width, out int height );
				var mask = DecodePixels( solid, false, out int maskWidth, out int maskHeight );
				if ( rgba is null || mask is null || width == 0 || height == 0 || maskWidth == 0 || maskHeight == 0 ) return null;

				var pixels = new byte[rgba.Length];
				for ( int y = 0; y < height; y++ )
				{
					int my = y * maskHeight / height;
					for ( int x = 0; x < width; x++ )
					{
						int at = ( y * width + x ) * 4, from = ( my * maskWidth + x * maskWidth / width ) * 4;
						pixels[at] = rgba[at];
						pixels[at + 1] = rgba[at + 1];
						pixels[at + 2] = rgba[at + 2];
						pixels[at + 3] = (byte)( ( mask[from] + mask[from + 1] + mask[from + 2] ) / 3 );
					}
				}

				return Texture.Create( width, height, ImageFormat.RGBA8888 ).WithName( AssetPath( "cutout/" + colours ) ).WithData( pixels ).WithMips().Finish();
			}
			catch ( Exception )
			{
				return null;
			}
		} );
	}

	/// <summary>
	/// A leaf picture with everything fainter than the material's cut made fully empty, and the rest stretched
	/// over the whole range, so that no cut however low can bring the surround of the leaves back.
	/// </summary>
	Texture LoadLeafPicture( string colours, float cut )
	{
		return _shines.GetOrAdd( $"leaf:{colours}:{cut:0.00}", _ =>
		{
			try
			{
				var rgba = DecodePixels( colours, false, out int width, out int height );
				if ( rgba is null || width == 0 || height == 0 ) return null;

				float floor = Math.Clamp( cut, 0.05f, 0.9f ) * 255f;
				for ( int i = 3; i < rgba.Length; i += 4 )
					rgba[i] = rgba[i] < floor ? (byte)0 : (byte)Math.Clamp( 90f + ( rgba[i] - floor ) / ( 255f - floor ) * 165f, 0f, 255f );

				return Texture.Create( width, height, ImageFormat.RGBA8888 ).WithName( AssetPath( "leaves/" + colours ) ).WithData( rgba ).WithMips().Finish();
			}
			catch ( Exception )
			{
				return null;
			}
		} );
	}

	/// <summary>
	/// How high each point of a surface stands, taken from how bright its picture is there and spread over the
	/// whole range from lowest to highest. A stand-in for a height picture the game's files don't carry.
	/// </summary>
	/// <summary>
	/// How high each point of a surface stands, worked out from its relief picture where it has one. A relief
	/// picture says which way the surface leans at each point; the heights are whatever surface leans that way
	/// everywhere, found by going over the picture many times and letting each point settle between its
	/// neighbours. Without a relief picture, or if that fails, the brightness of the colours stands in.
	/// </summary>
	Texture LoadHeight( string colours, string relief )
	{
		if ( relief is null ) return LoadHeightByLight( colours );

		return _shines.GetOrAdd( $"height:{colours}:{relief}", _ =>
		{
			try
			{
				var leans = DecodePixels( relief, true, out int fullWidth, out int fullHeight );
				if ( leans is null || fullWidth < 8 || fullHeight < 8 ) return LoadHeightByLight( colours );

				// A quarter of a thousand points each way is plenty for a height picture, and keeps the settling quick.
				int step = Math.Max( 1, Math.Max( fullWidth, fullHeight ) / 256 );
				int width = fullWidth / step, height = fullHeight / step;
				var slopeX = new float[width * height];
				var slopeY = new float[width * height];
				for ( int y = 0; y < height; y++ )
				{
					for ( int x = 0; x < width; x++ )
					{
						int from = ( y * step * fullWidth + x * step ) * 4;
						float nx = leans[from] / 127.5f - 1f, ny = leans[from + 1] / 127.5f - 1f;
						float nz = MathF.Max( leans[from + 2] / 127.5f - 1f, 0.25f );
						slopeX[y * width + x] = -nx / nz;
						slopeY[y * width + x] = -ny / nz;
					}
				}

				// How much the leaning gathers or spreads at each point is what the heights have to answer for.
				var gathers = new float[width * height];
				for ( int y = 0; y < height; y++ )
				{
					int up = ( y + height - 1 ) % height, down = ( y + 1 ) % height;
					for ( int x = 0; x < width; x++ )
					{
						int left = ( x + width - 1 ) % width, right = ( x + 1 ) % width;
						gathers[y * width + x] = ( slopeX[y * width + right] - slopeX[y * width + left] ) * 0.5f + ( slopeY[down * width + x] - slopeY[up * width + x] ) * 0.5f;
					}
				}

				// Each point settles to the mean of its four neighbours, less its share of the gathering; the picture
				// is taken to repeat at its edges, as these pictures do on the surfaces they cover.
				var stands = new float[width * height];
				for ( int pass = 0; pass < 120; pass++ )
				{
					for ( int y = 0; y < height; y++ )
					{
						int up = ( y + height - 1 ) % height, down = ( y + 1 ) % height;
						for ( int x = 0; x < width; x++ )
						{
							int left = ( x + width - 1 ) % width, right = ( x + 1 ) % width;
							stands[y * width + x] = ( stands[y * width + left] + stands[y * width + right] + stands[up * width + x] + stands[down * width + x] - gathers[y * width + x] ) * 0.25f;
						}
					}
				}

				float low = float.MaxValue, high = float.MinValue;
				foreach ( float value in stands ) { low = MathF.Min( low, value ); high = MathF.Max( high, value ); }
				if ( high - low < 1e-5f ) return LoadHeightByLight( colours );

				// Which way round a relief picture's leaning is written differs from one to the next. Gaps and
				// creases are painted dark far more often than light, so the heights are turned over if they come
				// out saying that the dark parts of the colours stand high.
				var painted = DecodePixels( colours, false, out int paintWidth, out int paintHeight );
				if ( painted is not null && paintWidth >= width && paintHeight >= height )
				{
					double sumH = 0, sumL = 0, sumHL = 0, sumHH = 0, sumLL = 0;
					int count = 0;
					for ( int y = 0; y < height; y += 2 )
					{
						for ( int x = 0; x < width; x += 2 )
						{
							int from = ( y * paintHeight / height * paintWidth + x * paintWidth / width ) * 4;
							double light = painted[from] * 0.3 + painted[from + 1] * 0.59 + painted[from + 2] * 0.11;
							double h = stands[y * width + x];
							sumH += h; sumL += light; sumHL += h * light; sumHH += h * h; sumLL += light * light;
							count++;
						}
					}

					double together = sumHL / count - sumH / count * ( sumL / count );
					if ( together < 0 )
					{
						for ( int i = 0; i < stands.Length; i++ ) stands[i] = high + low - stands[i];
					}
				}

				var pixels = new byte[width * height * 4];
				for ( int i = 0; i < stands.Length; i++ )
				{
					byte level = (byte)Math.Clamp( ( stands[i] - low ) / ( high - low ) * 255f, 0f, 255f );
					pixels[i * 4] = pixels[i * 4 + 1] = pixels[i * 4 + 2] = level;
					pixels[i * 4 + 3] = 255;
				}

				return Texture.Create( width, height, ImageFormat.RGBA8888 ).WithName( AssetPath( "height/" + relief ) ).WithData( pixels ).WithMips().Finish();
			}
			catch ( Exception )
			{
				return LoadHeightByLight( colours );
			}
		} );
	}

	Texture LoadHeightByLight( string colours )
	{
		return _shines.GetOrAdd( $"height:{colours}", _ =>
		{
			try
			{
				var rgba = DecodePixels( colours, false, out int width, out int height );
				if ( rgba is null || width == 0 || height == 0 ) return null;

				float low = 255f, high = 0f;
				for ( int i = 0; i < rgba.Length; i += 4 )
				{
					float light = rgba[i] * 0.3f + rgba[i + 1] * 0.59f + rgba[i + 2] * 0.11f;
					if ( light < low ) low = light;
					if ( light > high ) high = light;
				}

				float span = MathF.Max( high - low, 1f );
				var pixels = new byte[rgba.Length];
				for ( int i = 0; i < rgba.Length; i += 4 )
				{
					float light = rgba[i] * 0.3f + rgba[i + 1] * 0.59f + rgba[i + 2] * 0.11f;
					byte level = (byte)Math.Clamp( ( light - low ) / span * 255f, 0f, 255f );
					pixels[i] = pixels[i + 1] = pixels[i + 2] = level;
					pixels[i + 3] = 255;
				}

				return Texture.Create( width, height, ImageFormat.RGBA8888 ).WithName( AssetPath( "height/" + colours ) ).WithData( pixels ).WithMips().Finish();
			}
			catch ( Exception )
			{
				return null;
			}
		} );
	}

	/// <summary>Make materials that ask for vertex shading with this mount's own shader. Off, they are made like the rest and go without it.</summary>
	public static bool UseOwnShader { get; set; } = true;

	/// <summary>Make plants with the mount's own shader, which sways them without a wind. Off, they are made with the engine's plant shader and stand nearly still.</summary>
	public static bool PlantsOnOwnShader { get; set; } = true;

	/// <summary>Use the mount's own shader on weapons, characters and vehicles too, wherever a material asks for something only it can do. Off, only props, buildings and nature get it.</summary>
	public static bool OwnShaderEverywhere { get; set; } = true;

	/// <summary>How far plants lean to and fro: none at 0, gentle at 1.</summary>
	public static float PlantSway { get; set; } = 1f;

	/// <summary>Make plants with the engine's own plant shader. Off, they are made like everything else and stand still.</summary>
	public static bool UsePlantShader { get; set; } = true;

	Texture _plantSurface;

	// The engine's shaders have gone by two ways of naming their settings; a setting is given under both.
	static void Put( Material material, string name, float value ) { material.Set( name, value ); material.Set( "g_fl" + name, value ); }
	static void Put( Material material, string name, Vector2 value ) { material.Set( name, value ); material.Set( "g_v" + name, value ); }
	static void Put( Material material, string name, Color value ) { material.Set( name, value ); material.Set( "g_v" + name, value ); }
	static void Put( Material material, string name, bool value ) { material.Set( name, value ); material.Set( "g_b" + name, value ); }

	readonly Dictionary<byte, Texture> _greys = new();

	/// <summary>A small picture of one even grey, for surface inputs that are the same all over. Call with the creation lock held.</summary>
	Texture Grey( byte level )
	{
		level = (byte)( level / 8 * 8 );
		if ( !_greys.TryGetValue( level, out var texture ) )
			_greys[level] = texture = Solid( AssetPath( $"materials/grey_{level}" ), level, level, level );
		return texture;
	}

	static Color ParseColor( string text )
	{
		if ( string.IsNullOrEmpty( text ) ) return Color.White;
		var parts = text.Split( ',' );
		if ( parts.Length < 3 ) return Color.White;
		return new Color( parts[0].ToFloat( 1f ), parts[1].ToFloat( 1f ), parts[2].ToFloat( 1f ) );
	}

	/// <summary>
	/// CryEngine space (X right, Y forward, Z up, metres) to scene space (X forward, Y left, Z up, inches).
	/// </summary>
	public static Vector3 ToScene( System.Numerics.Vector3 v ) => new Vector3( v.Y, -v.X, v.Z ) * Scale;

	public static Vector3 ToSceneDirection( System.Numerics.Vector3 v ) => new Vector3( v.Y, -v.X, v.Z );

	public object CreateLock => _createLock;

	/// <summary>Scene rotation for a rotation in the game's axes: the same turn, seen through the axis swap.</summary>
	public static Rotation ToSceneRotation( System.Numerics.Quaternion q ) => new Rotation( q.Y, -q.X, q.Z, q.W );

	readonly Dictionary<string, Formats.DbaFile> _animations = new();

	/// <summary>An animation database, read once and kept.</summary>
	public Formats.DbaFile LoadAnimations( string file )
	{
		file = Formats.PakFile.Normalize( file );
		lock ( _animations )
		{
			if ( _animations.TryGetValue( file, out var known ) ) return known;

			Formats.DbaFile database = null;
			try
			{
				var data = ReadFile( file );
				if ( data is not null ) database = new Formats.DbaFile( data, file );
			}
			catch ( Exception e )
			{
				Log.Warning( $"Crysis: couldn't read animations {file}: {e.Message}" );
			}

			_animations[file] = database;
			return database;
		}
	}
}
