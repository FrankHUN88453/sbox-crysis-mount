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

	public static GameMount Current { get; private set; }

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

	protected override Task Mount( MountContext context )
	{
		if ( _fileSystem is null ) return Task.CompletedTask;

		Current = this;

		foreach ( var name in new[] { "objects", "objectsch", "objectslb", "objectslba1", "objectslba2", "objectsw", "textures", "texturestr1", "texturestr2", "gamedata", "scripts", "sounds", "music", "animations" } )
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
					if ( entry.Name.EndsWith( ".fsb" ) && !_files.ContainsKey( entry.Name ) ) _files[entry.Name] = entry;
				break;
			}
		}
		catch ( Exception e )
		{
			context.AddError( $"Couldn't open the spoken lines: {e.Message}" );
		}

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
			else if ( name.EndsWith( ".fsb" ) )
			{
				sounds += AddBank( context, entry, used );
			}
		}

		int weapons = Weapons.WeaponPrefab.AddAll( this, context );
		Suit.SuitPrefab.Add( context );
		int supplies = Items.SupplyPrefab.AddAll( this, context );
		int levels = Levels.LevelPrefab.AddAll( this, context );
		Levels.LevelScene.AddAll( this, context );

		Log.Info( $"Crysis: {models} models, {textures} textures, {sounds} sounds, {weapons} weapons, {supplies} supplies, {levels} levels" );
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
		_fallback = null;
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
		return _files.TryGetValue( PakFile.Normalize( name ), out var entry ) ? entry.Read() : null;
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

	byte[] DecodePixels( string dds, bool normalMap, out int width, out int height )
	{
		width = height = 0;
		byte[] header;
		int split = 0;
		if ( _files.TryGetValue( dds + ".0", out var first ) )
		{
			header = first.Read();
			while ( _files.ContainsKey( $"{dds}.{split + 1}" ) ) split++;
		}
		else if ( _files.TryGetValue( dds, out var whole ) )
		{
			header = whole.Read();
		}
		else
		{
			return null;
		}

		var image = DdsFile.ReadHeader( header );
		if ( image is null || image.IsCube || image.Format == DdsFile.Layout.Unknown ) return null;

		int mip = image.PickMip( Math.Clamp( TextureSize, 64, 8192 ) );
		var data = image.ReadMip( mip, split, i => _files.TryGetValue( $"{dds}.{i}", out var part ) ? part.Read() : null, out int offset );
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

	XmlNode MaterialFile( string mtl )
	{
		return _materialFiles.GetOrAdd( mtl, path =>
		{
			var data = ReadFile( path );
			return data is null ? null : XmlNode.Parse( data );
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
			if ( subs is not null && subs.Children.Count > 0 )
				node = subs.Children[Math.Clamp( subMaterial, 0, subs.Children.Count - 1 )];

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

	readonly ConcurrentDictionary<string, string> _surfaceKinds = new();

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

	/// <summary>One named part of a model file as a model of its own.</summary>
	public Model LoadPart( string file, string part )
	{
		file = PakFile.Normalize( file );
		return _partModels.GetOrAdd( $"{file}#{part}", key =>
		{
			try
			{
				return ModelLoader.Build( this, file, AssetPath( $"{file}_{part.TrimStart( (char)36 )}.vmdl" ), x => x == part );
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
				_fallback.Set( "Color", Texture.White );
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

	Material CreateMaterial( XmlNode node, string key )
	{
		string shader = node.Get( "Shader", "Illum" );
		ShaderUse.AddOrUpdate( shader, key, ( _, seen ) => seen.Length > 400 ? seen : seen + " | " + key );
		if ( shader.Equals( "Nodraw", StringComparison.OrdinalIgnoreCase ) ) return null;

		// Lenses and sight glass are drawn by shaders of the game's own that bend or mark what is seen through them.
		// Drawn plainly they are black discs, so they are left clear instead.
		if ( shader.Equals( "Scopes", StringComparison.OrdinalIgnoreCase ) || shader.Equals( "Specialeffects", StringComparison.OrdinalIgnoreCase ) ) return null;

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
				Put( beam, "OpacityScale", streak is null ? 0.1f : 0.9f );
				Put( beam, "SelfIllumScale", streak is null ? 0.5f : 3f );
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

		// Parts flagged as never drawn or as stand-ins for collision are left out, whatever shader they name.
		int flags = node.GetInt( "MtlFlags", 0 );
		if ( ( flags & 0x400 ) != 0 || ( flags & 0x2000 ) != 0 ) return null;
		var tint = ParseColor( node.Get( "Diffuse" ) );

		// Beams of light, flares and the sky itself are drawn by the game in ways of its own; as plain surfaces they are slabs.
		if ( shader.StartsWith( "Lightbeam", StringComparison.OrdinalIgnoreCase ) || shader.StartsWith( "Light.", StringComparison.OrdinalIgnoreCase ) || shader.StartsWith( "Sky", StringComparison.OrdinalIgnoreCase ) ) return null;

		// Plants are made with the engine's own shader for them, which sways them in the wind and lets light through their leaves.
		bool plant = UsePlantShader && shader.Equals( "Vegetation", StringComparison.OrdinalIgnoreCase );
		bool water = shader.StartsWith( "Water", StringComparison.OrdinalIgnoreCase ) || shader.Equals( "Liquid", StringComparison.OrdinalIgnoreCase );
		bool cloud = shader.Contains( "Cloud", StringComparison.OrdinalIgnoreCase ) || shader.Equals( "VolumeObject", StringComparison.OrdinalIgnoreCase );
		bool lightish = shader.Contains( "particles", StringComparison.OrdinalIgnoreCase ) || shader.Contains( "beam", StringComparison.OrdinalIgnoreCase ) || shader.Equals( "Hologram", StringComparison.OrdinalIgnoreCase )
			|| shader.Equals( "Muzzleflash", StringComparison.OrdinalIgnoreCase ) || shader.StartsWith( "Fx_", StringComparison.OrdinalIgnoreCase );
		bool screen = shader.Equals( "Monitor", StringComparison.OrdinalIgnoreCase );
		bool ice = shader.Equals( "Ice", StringComparison.OrdinalIgnoreCase );
		bool eye = shader.Contains( "Eye", StringComparison.OrdinalIgnoreCase );

		// Walls, rocks and the like whose material asks for the shading kept at the model's vertices are made with
		// this mount's own shader, which lays that shading on; the engine's stock one has no place for it.
		string asks = node.Get( "StringGenMask", "" );
		bool asksShade = asks.Contains( "%VERTCOLORS", StringComparison.OrdinalIgnoreCase );
		bool asksDepth = asks.Contains( "%PARALLAX_OCCLUSION_MAPPING", StringComparison.OrdinalIgnoreCase ) || asks.Contains( "%OFFSET_BUMP_MAPPING", StringComparison.OrdinalIgnoreCase ) || asks.Contains( "%OFFSETBUMPMAPPING", StringComparison.OrdinalIgnoreCase );
		bool shaded = UseOwnShader && ( asksShade || asksDepth ) && !plant && !water && !cloud && !lightish
			&& !shader.Equals( "Glass", StringComparison.OrdinalIgnoreCase )
			&& ( key.StartsWith( "objects/library", StringComparison.OrdinalIgnoreCase ) || key.StartsWith( "objects/natural", StringComparison.OrdinalIgnoreCase ) || key.StartsWith( "materials/", StringComparison.OrdinalIgnoreCase ) );

		lock ( _createLock )
		{
			var material = Material.Create( AssetPath( "materials/" + key ), plant ? "shaders/foliage.shader" : shaded ? "shaders/crytek/surface.shader" : "shaders/complex.shader" );
			// Each of the game's shaders stands for a kind of stuff, and each kind is shown in its own way:
			// glass is seen through, leaves are cut out by their picture, cloth and skin are dull, metal gleams.
			bool glass = shader.Equals( "Glass", StringComparison.OrdinalIgnoreCase );
			bool leaves = shader.Equals( "Vegetation", StringComparison.OrdinalIgnoreCase );
			bool soft = shader.Equals( "Cloth", StringComparison.OrdinalIgnoreCase ) || shader.Equals( "Humanskin", StringComparison.OrdinalIgnoreCase ) || shader.Equals( "Hair", StringComparison.OrdinalIgnoreCase );

			if ( glass ) material.SetFeature( "F_TRANSLUCENT", 1 );
			else if ( alphaTest > 0f ) material.SetFeature( "F_ALPHA_TEST", 1 );
			else if ( opacity < 0.995f || overlay || cutout ) material.SetFeature( "F_TRANSLUCENT", 1 );

			material.Set( "Color", color ?? Texture.White );
			SetSurfaceDefaults( material, normal );

			if ( shaded )
			{
				// The same things the stock shader is told, under this shader's own names for them.
				bool ofMetal = shader.Equals( "Metal", StringComparison.OrdinalIgnoreCase );
				float keen = Math.Clamp( node.GetFloat( "Shininess", 0f ) / 255f, 0f, 1f );
				if ( !ApplyShine( material, shine, node, false ) )
					material.Set( "Roughness", Grey( (byte)Math.Clamp( 255f * ( 0.85f - keen * 0.6f - ( ofMetal ? 0.15f : 0f ) ), ofMetal ? 50f : 105f, 230f ) ) );
				material.Set( "Metalness", ofMetal ? 0.85f : 0f );

				var hue = color is null ? tint : new Color( Math.Clamp( tint.r, 0.5f, 1f ), Math.Clamp( tint.g, 0.5f, 1f ), Math.Clamp( tint.b, 0.5f, 1f ) );
				material.Set( "TintColor", new Vector3( hue.r, hue.g, hue.b ) );
				material.Set( "VertexShade", asksShade ? 1f : 0f );

				if ( laid is not null && laid.Attributes.Count > 0 )
				{
					float across = laid.GetFloat( "TileU", 1f ), down = laid.GetFloat( "TileV", 1f );
					material.Set( "Repeats", new Vector2( MathF.Abs( across ) < 0.001f ? 1f : across, MathF.Abs( down ) < 0.001f ? 1f : down ) );
					material.Set( "Shift", new Vector2( laid.GetFloat( "OffsetU", 0f ), laid.GetFloat( "OffsetV", 0f ) ) );
					material.Set( "Slide", new Vector2( laid.GetInt( "TexMod_UOscillatorType", 0 ) == 1 ? laid.GetFloat( "TexMod_UOscillatorRate", 0f ) : 0f, laid.GetInt( "TexMod_VOscillatorType", 0 ) == 1 ? laid.GetFloat( "TexMod_VOscillatorRate", 0f ) : 0f ) );
				}

				var pattern = fine is null ? null : LoadTexture( fine, false );
				material.Set( "Detail", pattern ?? Grey( 128 ) );
				if ( pattern is not null )
				{
					float fineAcross = fineLaid?.GetFloat( "TileU", 1f ) ?? 1f, fineDown = fineLaid?.GetFloat( "TileV", 1f ) ?? 1f;
					material.Set( "DetailRepeats", new Vector2( MathF.Abs( fineAcross ) < 0.001f ? 1f : fineAcross, MathF.Abs( fineDown ) < 0.001f ? 1f : fineDown ) );
					material.Set( "DetailStrength", Math.Clamp( node.Child( "PublicParams" )?.GetFloat( "DetailTextureStrength", 0.5f ) ?? 0.5f, 0.15f, 0.8f ) );
				}

				float lit = node.GetFloat( "GlowAmount", 0f );
				if ( lit >= 0.05f ) material.Set( "GlowStrength", 0.6f + Math.Clamp( lit, 0f, 1f ) * 1.4f );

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
				var stands = asksDepth && diffuse is not null ? LoadHeight( diffuse ) : null;
				material.Set( "Height", stands ?? Grey( 255 ) );
				if ( stands is not null )
				{
					var said = node.Child( "PublicParams" );
					float deep = said?.GetFloat( "PomDisplacement", said.GetFloat( "ObmDisplacement", said.GetFloat( "BumpOffset", 0.02f ) ) ) ?? 0.02f;
					material.Set( "Depth", Math.Clamp( MathF.Abs( deep ), 0.006f, 0.035f ) );
				}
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
			ApplyFineDetail( material, fine, fineLaid, node );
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
			float metalness = metal ? 0.85f : weapon ? Math.Clamp( 0.12f + reflects * 0.3f, 0f, 0.42f ) : 0f;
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
			if ( alphaTest > 0f ) Put( material, "AlphaTestReference", alphaTest );

			// Leaves are single sheets seen from both sides, and so is anything the game marks as two sided:
			// drawn from the front only, a crown seen from below is half missing.
			bool sheet = ( flags & 0x2 ) != 0 || node.Get( "StringGenMask", "" ).Contains( "%LEAVES", StringComparison.OrdinalIgnoreCase );
			if ( sheet ) material.SetFeature( "F_RENDER_BACKFACES", 1 );
			if ( opacity < 0.995f ) Put( material, "OpacityScale", MathF.Max( opacity, 0.9f ) );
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

	readonly ConcurrentDictionary<string, Texture> _shines = new();

	/// <summary>
	/// Where the material's own picture of its shine is bright the surface is made smooth, where it is dark, rough.
	/// False when the material has no such picture. Call with the creation lock held.
	/// </summary>
	bool ApplyShine( Material material, string shine, XmlNode node, bool soft )
	{
		if ( shine is null ) return false;

		// Some materials keep how smooth they are apart from how bright they shine, in the picture's fourth channel.
		bool apart = node.Get( "StringGenMask", "" ).Contains( "%GLOSS_MAP", StringComparison.OrdinalIgnoreCase );
		var rough = _shines.GetOrAdd( $"{shine}#{( apart ? 1 : 0 )}#{( soft ? 1 : 0 )}", _ =>
		{
			try
			{
				var rgba = DecodePixels( shine, false, out int width, out int height );
				if ( rgba is null || width == 0 || height == 0 ) return null;

				var pixels = new byte[rgba.Length];
				for ( int i = 0; i < rgba.Length; i += 4 )
				{
					float bright = apart ? rgba[i + 3] : MathF.Max( rgba[i], MathF.Max( rgba[i + 1], rgba[i + 2] ) );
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
	Texture LoadHeight( string colours )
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
				if ( data is not null ) database = new Formats.DbaFile( data );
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
