using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Sandbox;
using CrysisMount.Formats;

namespace CrysisMount.Effects;

/// <summary>
/// What the game shows and plays where something hits a surface, read from its own files: the table in
/// libs/materialeffects/materialeffects.xml says, for each kind of round and each kind of surface, which effect
/// of which library in libs/materialeffects/fxlibs to use; the library lists its particles and sounds.
/// </summary>
public static class MaterialEffects
{
	/// <summary>One effect of a library: groups of particles of which one is picked each time, and its sounds.</summary>
	sealed class Hit
	{
		public readonly List<List<Spark>> Particles = new();
		public readonly List<string> Sounds = new();
		public readonly List<List<Mark>> Decals = new();
	}

	/// <summary>A decal by its material, how big it is (metres, picked between the two) and how long it stays.</summary>
	readonly record struct Mark( string Material, float Smallest, float Largest, float Life, float Turn );

	/// <summary>A particle effect by the game's name, and how big it is drawn near and far.</summary>
	readonly record struct Spark( string Name, float Near, float Far, float FarAway );

	static readonly object _lock = new();
	static GameMount _readFor;
	static Dictionary<string, Dictionary<string, string>> _table;
	static readonly Dictionary<string, Dictionary<string, Hit>> _libraries = new( StringComparer.OrdinalIgnoreCase );
	static readonly Dictionary<string, List<string>> _samples = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>
	/// This engine's surfaces by the game's: the game's surfaces are named mat_..., this engine's by plain words.
	/// The first word found in the surface's name decides.
	/// </summary>
	static readonly (string Word, string Game)[] Surfaces =
	{
		("flesh", "mat_flesh"), ("blood", "mat_flesh"), ("kevlar", "mat_kevlar"), ("glass", "mat_glass"), ("window", "mat_glass"),
		("chain", "mat_metal_chainlink"), ("grate", "mat_metal_grate"), ("pipe", "mat_metal_pipe"), ("sheet", "mat_metal_sheet"), ("metal", "mat_metal"),
		("cardboard", "mat_cardboard"), ("paper", "mat_cardboard"), ("wood", "mat_wood"), ("plank", "mat_wood"),
		("grass", "mat_grass"), ("foliage", "mat_vegetation"), ("leaf", "mat_vegetation"), ("plant", "mat_vegetation"),
		("snow", "mat_snow"), ("ice", "mat_ice"), ("mud", "mat_mud"), ("water", "mat_water"), ("sand", "mat_sand_dry"),
		("gravel", "mat_gravel"), ("pebble", "mat_gravel"), ("dirt", "mat_soil"), ("soil", "mat_soil"), ("earth", "mat_soil"),
		("asphalt", "mat_asphalt"), ("tile", "mat_tile"), ("ceramic", "mat_tile"), ("concrete", "mat_concrete"), ("brick", "mat_concrete"),
		("plaster", "mat_concrete"), ("rock", "mat_rock"), ("stone", "mat_rock"),
		("rubber", "mat_rubber"), ("tire", "mat_rubber"), ("plastic", "mat_plastic"), ("cloth", "mat_fabric"), ("fabric", "mat_fabric"),
		("carpet", "mat_fabric"), ("canvas", "mat_canvas"),
	};

	/// <summary>The game's surface for one of this engine's, by its name.</summary>
	public static string GameSurface( string surface )
	{
		surface = ( surface ?? "" ).ToLowerInvariant();
		if ( surface.StartsWith( "mat_" ) ) return surface;
		foreach ( var (word, game) in Surfaces )
			if ( surface.Contains( word ) ) return game;
		return "mat_default";
	}

	/// <summary>
	/// Show and play what the game does where a round of <paramref name="ammo"/> hits <paramref name="surface"/>.
	/// False when the game has nothing for it.
	/// </summary>
	public static bool PlayHit( string ammo, string surface, Vector3 position, Vector3 normal, GameObject struck = null )
	{
		if ( Application.IsDedicatedServer ) return false;
		var mount = GameMount.Current;
		if ( mount is null ) return false;

		// One of the game's own objects says what it is made of in the game's words: of those, the one that
		// was given the surface the shot found, else the one most of it is made of.
		string game = GameSurface( surface );
		var model = struck.IsValid() ? struck.Components.Get<ModelRenderer>( FindMode.EverythingInSelfAndAncestors )?.Model?.ResourcePath : null;
		var own = mount.GameSurfacesOf( model );
		if ( own.Count > 0 )
		{
			var named = surface ?? "";
			game = own.Where( x => string.Equals( x.Here, named, StringComparison.OrdinalIgnoreCase ) ).Select( x => x.Game ).FirstOrDefault() ?? own[0].Game;
		}

		Hit hit;
		lock ( _lock )
		{
			Read( mount );
			hit = Find( mount, ammo, game ) ?? Find( mount, "bullet", game );
		}
		if ( hit is null ) return false;

		bool shown = false;
		var away = Rotation.LookAt( normal );
		var eye = Game.ActiveScene?.Camera?.WorldPosition ?? position;
		float metres = ( eye - position ).Length / GameMount.Scale;
		foreach ( var group in hit.Particles )
		{
			if ( group.Count == 0 ) continue;
			var spark = group[Random.Shared.Next( group.Count )];
			// The game draws an effect bigger the further away it is, so it still shows from afar.
			float scale = spark.FarAway > 0f ? spark.Near + ( spark.Far - spark.Near ) * Math.Clamp( metres / spark.FarAway, 0f, 1f ) : spark.Near;
			if ( EffectPlayer.Play( spark.Name, position + normal, away, null, false, 3f, Math.Max( scale, 0.05f ) ) is not null ) shown = true;
		}

		foreach ( var group in hit.Decals )
		{
			if ( group.Count == 0 ) continue;
			if ( PlaceDecal( mount, group[Random.Shared.Next( group.Count )], position, normal, struck ) ) shown = true;
		}

		foreach ( var sound in hit.Sounds ) PlaySound( mount, sound, position );
		return shown;
	}

	/// <summary>How long a mark stays where the game gives it no time of its own.</summary>
	public static float DecalLife { get; set; } = 30f;

	static readonly Dictionary<string, DecalDefinition> _decals = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>A mark of one of the game's decal materials, <paramref name="metres"/> across.</summary>
	public static bool PlaceMark( string material, Vector3 position, Vector3 normal, float metres, float life, GameObject struck = null )
	{
		var mount = GameMount.Current;
		return mount is not null && PlaceDecal( mount, new Mark( material, metres, metres, life, -1f ), position, normal, struck );
	}

	static bool PlaceDecal( GameMount mount, Mark mark, Vector3 position, Vector3 normal, GameObject struck )
	{
		DecalDefinition found;
		lock ( _lock )
		{
			if ( !_decals.TryGetValue( mark.Material, out found ) )
			{
				// One unit across; each mark is drawn at its own size by its scale.
				found = mount.LoadDecal( mark.Material ) is { } look
					? new DecalDefinition { ColorTexture = look.Color, NormalTexture = look.Normal, Tint = look.Tint, Width = 1f, Height = 1f }
					: null;
				_decals[mark.Material] = found;
			}
		}
		if ( found is null ) return false;

		var go = new GameObject( true, "Crysis decal" );
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		go.WorldPosition = position + normal;
		go.WorldRotation = Rotation.LookAt( -normal );
		// It stays on what was hit, so it moves with it.
		if ( struck.IsValid() ) go.SetParent( struck, true );

		var decal = go.Components.Create<Decal>();
		decal.Decals = new List<DecalDefinition> { found };
		decal.Scale = Random.Shared.Float( mark.Smallest, MathF.Max( mark.Smallest, mark.Largest ) ) * GameMount.Scale;
		decal.Rotation = mark.Turn >= 0f ? mark.Turn.RadianToDegree() : Random.Shared.Float( 0f, 360f );
		decal.LifeTime = mark.Life > 0f ? mark.Life : DecalLife;
		decal.Transient = true;
		return true;
	}

	static void Read( GameMount mount )
	{
		if ( _readFor == mount && _table is not null ) return;
		_readFor = mount;
		_libraries.Clear();
		_samples.Clear();
		_decals.Clear();
		_table = new Dictionary<string, Dictionary<string, string>>( StringComparer.OrdinalIgnoreCase );

		var data = mount.ReadFile( "libs/materialeffects/materialeffects.xml" );
		if ( data is null ) return;

		// A spreadsheet: the first row names the surfaces across, each row after it starts with what hits them.
		var text = Encoding.UTF8.GetString( data );
		List<string> across = null;
		foreach ( Match row in Regex.Matches( text, @"<Row[^>]*>(.*?)</Row>", RegexOptions.Singleline ) )
		{
			var cells = Cells( row.Groups[1].Value );
			if ( across is null )
			{
				across = cells;
				continue;
			}
			if ( cells.Count == 0 || string.IsNullOrWhiteSpace( cells[0] ) ) continue;

			var line = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
			for ( int i = 1; i < cells.Count && i < across.Count; i++ )
			{
				string name = across[i].Replace( " ", "" );
				if ( name.Length > 0 && cells[i].Length > 0 ) line[name] = cells[i];
			}
			_table.TryAdd( cells[0].Trim(), line );
		}
	}

	/// <summary>The cells of a spreadsheet row, at their columns (a cell can say it skips ahead).</summary>
	static List<string> Cells( string row )
	{
		var cells = new List<string>();
		foreach ( Match cell in Regex.Matches( row, @"<Cell([^>]*?)(?:/>|>(.*?)</Cell>)", RegexOptions.Singleline ) )
		{
			var index = Regex.Match( cell.Groups[1].Value, @"ss:Index=""(\d+)""" );
			if ( index.Success )
				while ( cells.Count < int.Parse( index.Groups[1].Value ) - 1 ) cells.Add( "" );
			var value = Regex.Match( cell.Groups[2].Value, @"<Data[^>]*>(.*?)</Data>", RegexOptions.Singleline );
			cells.Add( value.Success ? value.Groups[1].Value.Trim() : "" );
		}
		return cells;
	}

	static Hit Find( GameMount mount, string ammo, string surface )
	{
		if ( string.IsNullOrEmpty( ammo ) || !_table.TryGetValue( ammo, out var line ) ) return null;
		if ( !line.TryGetValue( surface, out var said ) && !line.TryGetValue( "mat_default", out said ) ) return null;

		// "library:effect"; the collision tables also write "library:effect:other", which names the effect by its first two.
		var parts = said.Split( ':' );
		if ( parts.Length < 2 ) return null;
		var library = Library( mount, parts[0] );
		return library is not null && library.TryGetValue( parts[1], out var hit ) ? hit : null;
	}

	static Dictionary<string, Hit> Library( GameMount mount, string name )
	{
		if ( _libraries.TryGetValue( name, out var known ) ) return known;

		var effects = new Dictionary<string, Hit>( StringComparer.OrdinalIgnoreCase );
		_libraries[name] = effects;
		var data = mount.ReadFile( $"libs/materialeffects/fxlibs/{name}.xml" );
		if ( data is null ) return effects;

		var text = Regex.Replace( Encoding.UTF8.GetString( data ), @"<!--.*?-->", "", RegexOptions.Singleline );
		foreach ( Match effect in Regex.Matches( text, @"<Effect\s+name=""([^""]+)""[^>]*?(?:/>|>(.*?)</Effect>)", RegexOptions.Singleline ) )
		{
			var hit = new Hit();
			string body = effect.Groups[2].Value;

			// Each random group gives one of its particles; a particle on its own always plays.
			foreach ( Match group in Regex.Matches( body, @"<RandEffect[^>]*>(.*?)</RandEffect>", RegexOptions.Singleline ) )
			{
				var sparks = Sparks( group.Groups[1].Value );
				if ( sparks.Count > 0 ) hit.Particles.Add( sparks );
			}
			string alone = Regex.Replace( body, @"<RandEffect[^>]*>.*?</RandEffect>", "", RegexOptions.Singleline );
			foreach ( var spark in Sparks( alone ) ) hit.Particles.Add( new List<Spark> { spark } );

			// Decals the same way: one of each random group, every one on its own.
			foreach ( Match group in Regex.Matches( body, @"<RandEffect[^>]*>(.*?)</RandEffect>", RegexOptions.Singleline ) )
			{
				var marks = Marks( group.Groups[1].Value );
				if ( marks.Count > 0 ) hit.Decals.Add( marks );
			}
			foreach ( var mark in Marks( alone ) ) hit.Decals.Add( new List<Mark> { mark } );

			foreach ( Match sound in Regex.Matches( body, @"<Sound[^>]*>\s*<Name>([^<]+)</Name>", RegexOptions.Singleline ) )
				hit.Sounds.Add( sound.Groups[1].Value.Trim() );

			effects.TryAdd( effect.Groups[1].Value, hit );
		}
		return effects;
	}

	static List<Mark> Marks( string text )
	{
		var marks = new List<Mark>();
		foreach ( Match decal in Regex.Matches( text, @"<Decal([^>]*)>(.*?)</Decal>", RegexOptions.Singleline ) )
		{
			var material = Regex.Match( decal.Groups[2].Value, @"<Material>([^<]+)</Material>" );
			if ( !material.Success ) continue;
			var attributes = XmlNode.Parse( Encoding.UTF8.GetBytes( $"<Decal{decal.Groups[1].Value}/>" ) );
			float small = attributes?.GetFloat( "minscale", 0.1f ) ?? 0.1f;
			marks.Add( new Mark( material.Groups[1].Value.Trim(), small, attributes?.GetFloat( "maxscale", small ) ?? small,
				attributes?.GetFloat( "lifetime", 0f ) ?? 0f, attributes?.Get( "rotation" ) is null ? -1f : attributes.GetFloat( "rotation" ) ) );
		}
		return marks;
	}

	static List<Spark> Sparks( string text )
	{
		var sparks = new List<Spark>();
		foreach ( Match particle in Regex.Matches( text, @"<Particle[^>]*>\s*<Name([^>]*)>([^<]+)</Name>", RegexOptions.Singleline ) )
		{
			var attributes = XmlNode.Parse( Encoding.UTF8.GetBytes( $"<Name{particle.Groups[1].Value}/>" ) );
			float near = attributes?.GetFloat( "minscale", 1f ) ?? 1f;
			sparks.Add( new Spark( particle.Groups[2].Value.Trim(), near, attributes?.GetFloat( "maxscale", near ) ?? near, attributes?.GetFloat( "maxscaledist", 0f ) ?? 0f ) );
		}
		return sparks;
	}

	/// <summary>
	/// A sound by the game's event name ("sounds/physics:bullet_impact:mat_grass"): its recordings are the bank's
	/// samples named after the surface, as "impact_mat_metal_thick_01" or "impact_dirt_02".
	/// </summary>
	static void PlaySound( GameMount mount, string sound, Vector3 position )
	{
		var parts = sound.Split( ':' );
		if ( parts.Length < 3 ) return;
		string key = $"{parts[0]}:{parts[1]}:{parts[2]}";

		List<string> found;
		lock ( _lock )
		{
			if ( !_samples.TryGetValue( key, out found ) )
				_samples[key] = found = parts[1].StartsWith( "footstep", StringComparison.OrdinalIgnoreCase )
					? Steps( mount, parts[0], parts[2] )
					: Samples( mount, parts[0], parts[2] );
		}
		if ( found.Count == 0 ) return;

		var file = SoundFile.Load( found[Random.Shared.Next( found.Count )] );
		if ( !file.IsValid() ) return;
		var handle = Sound.PlayFile( file, 0.8f, Random.Shared.Float( 0.95f, 1.05f ) );
		if ( handle.IsValid() ) handle.Position = position;
	}

	/// <summary>Where the game's own surface has no recordings of its own, the nearest that has.</summary>
	static readonly Dictionary<string, string> Nearest = new( StringComparer.OrdinalIgnoreCase )
	{
		["grass"] = "vegetation", ["soil"] = "dirt", ["gravel"] = "dirt", ["mud"] = "dirt", ["wet"] = "dirt", ["snow"] = "sand",
		["rock"] = "concrete", ["asphalt"] = "concrete", ["tile"] = "concrete", ["vegetation"] = "wood_hollow",
		["cardboard"] = "wood_hollow", ["plastic"] = "dull", ["rubber"] = "dull", ["fabric"] = "dull", ["metal"] = "metal_thick",
		["glass"] = "glass_thick", ["water"] = "water_splash", ["log"] = "dull", ["vehicle"] = "glass_thick",
	};

	/// <summary>
	/// The game's footstep recordings by the surface its events name: they are filed as "f_&lt;ground&gt;_walk_01",
	/// with the ground in a word of its own ("drysand", "woodhollow", "_dirt").
	/// </summary>
	static readonly (string Surface, string Ground)[] StepGrounds =
	{
		("sand_wet", "wetsand"), ("sand", "drysand"), ("snow", "drysand"), ("ice", "ice"), ("concrete_wet", "concretewet"), ("wet", "concretewet"),
		("concrete", "_concrete"), ("tile", "_concrete"), ("asphalt", "_concrete"), ("rock", "_concrete"), ("road", "_concrete"),
		("grass", "grasstall"), ("vegetation", "vegetation"), ("leaves", "vegetation"), ("twigs", "twigs"), ("canopy", "vegetation"),
		("gravel", "gravel"), ("pebble", "gravel"), ("mud", "mud"), ("water", "waterkneedeep"),
		("chainlink", "metalchainlink"), ("grate", "metalgrate"), ("rubble_metal", "rubblemetal"), ("rubble_wood", "rubblewood"),
		("rubble_stone", "rubblestone"), ("rubble", "rubblemixed"), ("metal", "metalthick"), ("wood", "woodhollow"),
		("dirt", "_dirt"), ("soil", "_dirt"),
	};

	static List<string> Steps( GameMount mount, string group, string name )
	{
		string project = PakFile.Normalize( group ).TrimEnd( '/' );
		var banks = new List<GameMount.SoundBank>();
		foreach ( var bank in new[] { "_combined", "" }.Select( x => mount.FindBank( $"{project}/{project.Split( '/' ).Last()}{x}" ) ) )
			if ( bank is not null ) banks.Add( bank );

		string surface = name.ToLowerInvariant();
		string ground = StepGrounds.FirstOrDefault( x => surface.Contains( x.Surface ) ).Ground ?? "_dirt";
		foreach ( var want in new[] { ground, "_dirt" } )
		{
			var hits = new List<string>();
			foreach ( var bank in banks )
				foreach ( var sample in bank.File.Samples.Where( x => x.Codec != FsbFile.Codec.Unknown ).Select( x => PakFile.Normalize( x.Name ) ).Distinct() )
					if ( Regex.Replace( sample, @"_?\d+$", "" ) == $"f_{want}_walk" )
						hits.Add( mount.AssetPath( $"{bank.Folder}/{sample}.vsnd" ) );
			if ( hits.Count > 0 ) return hits;
		}
		return new List<string>();
	}

	static List<string> Samples( GameMount mount, string group, string name )
	{
		// The game files sounds by project ("sounds/physics"), and the mount's banks by project and bank.
		string project = PakFile.Normalize( group ).TrimEnd( '/' );
		var banks = new List<GameMount.SoundBank>();
		foreach ( var bank in new[] { "_combined", "" }.Select( x => mount.FindBank( $"{project}/{project.Split( '/' ).Last()}{x}" ) ) )
			if ( bank is not null ) banks.Add( bank );

		string surface = name.ToLowerInvariant();
		if ( surface.StartsWith( "mat_" ) ) surface = surface[4..];
		var tried = new HashSet<string>();
		for ( string want = surface; !string.IsNullOrEmpty( want ) && tried.Add( want ); )
		{
			var hits = new List<string>();
			foreach ( var bank in banks )
				foreach ( var sample in bank.File.Samples.Where( x => x.Codec != FsbFile.Codec.Unknown ).Select( x => PakFile.Normalize( x.Name ) ).Distinct() )
				{
					string stem = Regex.Replace( sample, @"_?\d+$", "" );
					if ( stem == $"impact_mat_{want}" || stem == $"impact_{want}" || stem == $"bullet_impact_{want}" )
						hits.Add( mount.AssetPath( $"{bank.Folder}/{sample}.vsnd" ) );
				}
			if ( hits.Count > 0 ) return hits;

			// "metal_thick" → "metal"; a surface with nothing of its own sounds like its nearest kin.
			int cut = want.LastIndexOf( '_' );
			string shorter = cut > 0 ? want[..cut] : null;
			want = shorter ?? ( Nearest.TryGetValue( want, out var kin ) ? kin : null );
		}
		return new List<string>();
	}
}
