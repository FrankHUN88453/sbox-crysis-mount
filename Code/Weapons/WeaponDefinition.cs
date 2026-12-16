using System;
using System.Collections.Generic;
using System.Linq;
using CrysisMount.Formats;
using Sandbox;

namespace CrysisMount.Weapons;

/// <summary>
/// What the mount needs to know about one of the game's weapons, read out of the game's own item script.
/// </summary>
public sealed class WeaponDefinition
{
	public string Name;
	public string WorldModel;
	public string ViewModel;

	/// <summary>Whether it only strikes, and what the game's files say of the blow: how hard, how far, how long.</summary>
	public bool Melee;
	public float MeleeDamage, MeleeRange, MeleeDelay, MeleeDuration, MeleeImpulse;
	public int ClipSize = 30;
	public float RoundsPerMinute = 600f;
	public float Damage = 30f;
	public float ReloadTime = 2f;
	public bool Automatic;
	public int Pellets = 1;
	public float Spread = 1f;
	public string HoldType = WeaponHolds.Rifle;
	public int Slot = 2;
	public List<string> FireSounds = new();
	public List<string> ReloadSounds = new();
	public string DrySound;

	/// <summary>
	/// Item scripts that are weapons on paper but nothing a player holds and fires.
	/// </summary>
	static readonly string[] Skipped = { "ai", "tutorial", "debug", "ref", "mount", "turret", "platform", "fleet", "detonator", "binoculars", "grenade", "flashbang" };

	/// <summary>
	/// Sound banks that aren't named after the event group the item script refers to.
	/// </summary>
	static readonly Dictionary<string, string> BankAliases = new( StringComparer.OrdinalIgnoreCase )
	{
		["socom"] = "pistol",
		["dsg1"] = "sniper",
		["gaussrifle"] = "gauss",
		["tacgun"] = "tac_gun",
	};

	public static WeaponDefinition Read( GameMount mount, string scriptFile )
	{
		var data = mount.ReadFile( scriptFile );
		if ( data is null ) return null;

		var root = XmlNode.Parse( data );
		if ( root is null || !string.Equals( root.Name, "item", StringComparison.OrdinalIgnoreCase ) ) return null;

		string name = root.Get( "name" );
		if ( string.IsNullOrEmpty( name ) ) return null;

		string lower = name.ToLowerInvariant();
		if ( Skipped.Any( lower.Contains ) ) return null;

		var geometry = root.Child( "geometry" );
		string world = Existing( mount, geometry?.Child( "thirdperson" )?.Get( "name" ) );
		string view = Existing( mount, geometry?.Child( "firstperson" )?.Get( "name" ) );
		if ( world is null && view is null ) return null;

		// A character definition wraps the skinned model of the same name.
		if ( view is not null && view.EndsWith( ".cdf" ) )
			view = Existing( mount, view[..^4] + ".chr" ) ?? view;

		// A weapon that can be carried in pairs lists its off hand model first; the main hand is the one to show.
		if ( view is not null && view.Contains( "_left_" ) )
			view = Existing( mount, view.Replace( "_left_", "_right_" ) ) ?? view;

		var definition = new WeaponDefinition { Name = name, WorldModel = world ?? view, ViewModel = view ?? world };

		var modes = root.Child( "firemodes" );
		if ( modes is null ) return null;

		// The unnamed default mode holds the shared values, the first usable named one what the weapon starts in.
		XmlNode defaults = null, first = null;
		foreach ( var mode in modes.ChildrenNamed( "firemode" ) )
		{
			string type = mode.Get( "type", "" );
			if ( type.Equals( "default", StringComparison.OrdinalIgnoreCase ) ) { defaults ??= mode; continue; }
			if ( mode.Get( "enabled", "1" ) == "0" ) continue;
			if ( type.Equals( "Melee", StringComparison.OrdinalIgnoreCase ) ) continue;
			first ??= mode;
		}

		// Something that only strikes, such as bare hands, has no shot to describe: its blow is all there is to it.
		if ( first is null )
		{
			var blow = modes.ChildrenNamed( "firemode" ).FirstOrDefault( x => x.Get( "type", "" ).Equals( "Melee", StringComparison.OrdinalIgnoreCase ) )?.Child( "melee" );
			if ( blow is not null && defaults is null && view is not null )
			{
				// The game's files misspell one of these entries, so they are read by what they are called, not by their tag.
				float Said( string what, float fallback )
				{
					foreach ( var entry in blow.Children )
						if ( entry.Get( "name" ) == what ) return entry.GetFloat( "value", fallback );
					return fallback;
				}

				definition.Melee = true;
				definition.MeleeDamage = Said( "damage_AI", Said( "damage", 30f ) );
				definition.MeleeRange = Math.Clamp( Said( "range", 2f ), 0.5f, 4f );
				definition.MeleeDelay = Math.Clamp( Said( "delay", 0.13f ), 0f, 1f );
				definition.MeleeDuration = Math.Clamp( Said( "duration", 0.35f ), 0.15f, 2f );
				definition.MeleeImpulse = Said( "impulse", 100f );
				definition.ClipSize = 1;
				definition.RoundsPerMinute = 60f / definition.MeleeDuration;
				definition.Automatic = true;
				return definition;
			}
		}

		if ( defaults is null && first is null ) return null;

		var fire = Merge( defaults?.Child( "fire" ), first?.Child( "fire" ) );
		if ( !fire.ContainsKey( "damage" ) && !fire.ContainsKey( "rate" ) ) return null;

		definition.ClipSize = (int)Number( fire, "clip_size", 30f );
		definition.RoundsPerMinute = Math.Clamp( Number( fire, "rate", 600f ), 20f, 2400f );
		definition.Damage = Number( fire, "damage", 30f );
		definition.ReloadTime = Math.Clamp( Number( fire, "reload_time", 2f ), 0.3f, 8f );

		string firstType = first?.Get( "type", "" ) ?? "";
		definition.Automatic = firstType.Equals( "Rapid", StringComparison.OrdinalIgnoreCase )
			|| firstType.Equals( "Automatic", StringComparison.OrdinalIgnoreCase )
			|| Number( fire, "auto_fire", 0f ) > 0f && definition.RoundsPerMinute > 300f && !firstType.Equals( "Single", StringComparison.OrdinalIgnoreCase );

		var spread = Merge( defaults?.Child( "spread" ), first?.Child( "spread" ) );
		definition.Spread = Math.Clamp( Number( spread, "min", 1f ), 0.1f, 10f );

		var shotgun = Merge( defaults?.Child( "shotgun" ), first?.Child( "shotgun" ) );
		if ( shotgun.Count > 0 )
		{
			definition.Pellets = Math.Clamp( (int)Number( shotgun, "pellets", 6f ), 1, 20 );
			definition.Damage = Number( shotgun, "pelletdamage", definition.Damage );
			definition.Spread = Math.Clamp( Number( shotgun, "spread", 6f ), 1f, 12f );
			definition.HoldType = WeaponHolds.Shotgun;
			definition.Slot = 3;
		}

		if ( definition.ClipSize <= 0 ) definition.ClipSize = 1;

		string category = root.Get( "category", "" );
		if ( category.Equals( "small", StringComparison.OrdinalIgnoreCase ) || lower == "socom" )
		{
			definition.HoldType = WeaponHolds.Pistol;
			definition.Slot = 1;
		}
		else if ( lower is "law" or "tacgun" )
		{
			definition.HoldType = WeaponHolds.Shoulder;
			definition.Slot = 4;
		}

		// Which of the game's effects a shot sets off, and the bones they come from.
		var flash = ( first?.Child( "muzzleflash" ) ?? defaults?.Child( "muzzleflash" ) )?.Child( "firstperson" );
		definition.MuzzleEffect = flash?.Get( "effect" ) ?? "";
		definition.MuzzleBone = ( flash?.Get( "helper" ) ?? "" ).ToLowerInvariant();
		definition.FlashRadius = flash?.GetFloat( "light_radius", 0f ) ?? 0f;

		var shells = ( first?.Child( "reject" ) ?? defaults?.Child( "reject" ) )?.Child( "firstperson" );
		definition.ShellEffect = shells?.Get( "effect" ) ?? "";
		definition.ShellBone = ( shells?.Get( "helper" ) ?? "" ).ToLowerInvariant();

		FindSounds( mount, root, definition );
		FindAccessories( mount, root, definition );
		FindProjectile( mount, fire, definition );
		return definition;
	}

	public string MuzzleEffect = "", MuzzleBone = "", ShellEffect = "", ShellBone = "";

	/// <summary>How far the light of a shot reaches, in metres.</summary>
	public float FlashRadius;

	/// <summary>Things that can be fitted to the weapon, as "name|bone|model file".</summary>
	public List<string> Accessories = new();

	/// <summary>A quieter shot, for when something is fitted to the muzzle.</summary>
	public List<string> QuietFireSounds = new();

	/// <summary>Parts the weapon always carries, such as its magazine, as "name|bone|model file".</summary>
	public List<string> BuiltIn = new();

	static void FindAccessories( GameMount mount, XmlNode root, WeaponDefinition definition )
	{
		var list = root.Child( "accessories" );
		if ( list is null ) return;

		// What the weapon comes with: its magazine and whatever else it is never seen without.
		var initial = list.Child( "initialsetup" )?.ChildrenNamed( "accessory" ).Select( x => x.Get( "name" ) ?? "" ).ToList() ?? new List<string>();

		foreach ( var accessory in list.ChildrenNamed( "accessory" ) )
		{
			string name = accessory.Get( "name" );
			var attach = accessory.Child( "attach" );
			string helper = attach?.Get( "helper" );

			if ( !string.IsNullOrEmpty( name ) && !string.IsNullOrEmpty( helper ) && string.IsNullOrEmpty( attach.Get( "layer" ) )
				&& initial.Contains( name, StringComparer.OrdinalIgnoreCase ) && name.Contains( "ammo", StringComparison.OrdinalIgnoreCase ) )
			{
				var own = mount.ReadFile( $"scripts/entities/items/xml/accessories/{name.ToLowerInvariant()}.xml" );
				var shape = own is null ? null : XmlNode.Parse( own )?.Child( "geometry" );
				string part = Existing( mount, shape?.Child( "firstperson" )?.Get( "name" ) );
				if ( part is not null && part.EndsWith( ".cgf" ) ) definition.BuiltIn.Add( $"{name}|{helper.ToLowerInvariant()}|{part}" );
				continue;
			}
			// Entries without a layer are the magazine and loaded shells: parts of the weapon, not something to fit.
			if ( string.IsNullOrEmpty( name ) || string.IsNullOrEmpty( helper ) || string.IsNullOrEmpty( attach.Get( "layer" ) ) ) continue;

			var script = mount.ReadFile( $"scripts/entities/items/xml/accessories/{name.ToLowerInvariant()}.xml" );
			if ( script is null ) continue;

			var geometry = XmlNode.Parse( script )?.Child( "geometry" );
			string model = Existing( mount, geometry?.Child( "firstperson" )?.Get( "name" ) ) ?? Existing( mount, geometry?.Child( "thirdperson" )?.Get( "name" ) );
			if ( model is null || !model.EndsWith( ".cgf" ) ) continue;

			// The laser and the lamp share one housing; one entry for the pair is enough.
			if ( definition.Accessories.Any( x => x.EndsWith( "|" + model ) ) ) continue;
			definition.Accessories.Add( $"{name}|{helper.ToLowerInvariant()}|{model}" );
		}
	}

	/// <summary>What a launcher fires, when it fires something that flies and goes off rather than a bullet.</summary>
	public string ProjectileModel = "", TrailEffect = "", BlastEffect = "", BlastSound = "";
	public float ProjectileSpeed, ProjectileGravity, ProjectileThrust, ProjectileLife = 5f, BlastRadius;

	static void FindProjectile( GameMount mount, Dictionary<string, string> fire, WeaponDefinition definition )
	{
		if ( !fire.TryGetValue( "ammo_type", out var ammo ) || string.IsNullOrEmpty( ammo ) ) return;

		var data = mount.ReadFile( $"scripts/entities/items/xml/ammo/{ammo.ToLowerInvariant()}.xml" );
		var root = data is null ? null : XmlNode.Parse( data );
		var blast = root?.Child( "explosion" );
		var physics = root?.Child( "physics" );
		if ( blast is null || physics is null ) return;

		float Value( XmlNode node, string name, float fallback ) =>
			float.TryParse( node?.Param( name ), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v ) ? v : fallback;

		definition.ProjectileSpeed = Value( physics, "speed", 0f );
		if ( definition.ProjectileSpeed <= 0f ) return;

		definition.ProjectileThrust = Value( physics, "thrust", 0f );
		var gravity = ( physics.Param( "gravity" ) ?? "" ).Split( (char)44 );
		if ( gravity.Length == 3 && float.TryParse( gravity[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float g ) )
			definition.ProjectileGravity = -g;

		definition.BlastRadius = Math.Clamp( Value( blast, "max_radius", 8f ), 2f, 25f );
		definition.ProjectileLife = Math.Clamp( Value( root.Child( "params" ), "lifetime", 5f ), 1f, 12f );
		definition.ProjectileModel = Existing( mount, root.Child( "geometry" )?.Child( "firstperson" )?.Get( "name" ) ) ?? "";
		definition.TrailEffect = root.Child( "trail" )?.Param( "effect" ) ?? "";

		string named = blast.Param( "effect" );
		definition.BlastEffect = !string.IsNullOrEmpty( named ) ? named
			: blast.Param( "type" ) == "tac" ? "explosions.TAC.small_new" : "explosions.rocket.generic";

		// Any close explosion recording the game has for rockets will do for the bang.
		bool tac = blast.Param( "type" ) == "tac";
		var bank = ( tac ? mount.FindBank( "sounds/physics/physics_explosions_tac_gun" ) : null )
			?? mount.FindBank( "sounds/physics/physics_explosions_missiles" ) ?? mount.FindBank( "sounds/physics/physics_scar_grenade_explosion" ) ?? mount.FindBank( "sounds/physics/physics_combined" );
		var sample = bank?.File.Samples.Where( x => x.Codec != FsbFile.Codec.Unknown ).Select( x => PakFile.Normalize( x.Name ) )
			.Where( x => !x.Contains( "dist" ) && !x.Contains( "far" ) && !x.Contains( "water" ) && !x.Contains( "debris" ) )
			.OrderBy( x => x.Contains( "rocket" ) || x.Contains( "law" ) ? 0 : x.Contains( "close" ) || x.Contains( "near" ) ? 1 : 2 ).ThenBy( x => x ).FirstOrDefault();
		if ( sample is not null ) definition.BlastSound = mount.AssetPath( $"{bank.Folder}/{sample}.vsnd" );
	}

	static string Existing( GameMount mount, string file )
	{
		if ( string.IsNullOrWhiteSpace( file ) ) return null;
		file = PakFile.Normalize( file );
		return mount.FileExists( file ) ? file : null;
	}

	static Dictionary<string, string> Merge( params XmlNode[] nodes )
	{
		var values = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var node in nodes )
		{
			if ( node is null ) continue;
			foreach ( var param in node.ChildrenNamed( "param" ) )
			{
				string key = param.Get( "name" );
				if ( key is not null ) values[key] = param.Get( "value", "" );
			}
		}

		return values;
	}

	static float Number( Dictionary<string, string> values, string key, float fallback )
	{
		return values.TryGetValue( key, out var text ) ? text.ToFloat( fallback ) : fallback;
	}

	/// <summary>
	/// The script names sound events, which live in a format this mount doesn't read, so the samples are
	/// picked from the weapon's bank by what they are called.
	/// </summary>
	static void FindSounds( GameMount mount, XmlNode root, WeaponDefinition definition )
	{
		string group = null;
		foreach ( var action in root.Descendants( "action" ) )
		{
			if ( !string.Equals( action.Get( "name" ), "fire", StringComparison.OrdinalIgnoreCase ) ) continue;
			var reference = action.ChildrenNamed( "sound" ).Select( x => x.Get( "name", "" ) ).FirstOrDefault( x => x.Contains( ':' ) );
			var parts = reference?.Split( ':' );
			if ( parts is { Length: >= 2 } ) group = parts[1];
			break;
		}

		var candidates = new List<string>();
		if ( group is not null ) candidates.Add( group );
		candidates.Add( definition.Name );
		foreach ( var candidate in candidates.ToArray() )
			if ( BankAliases.TryGetValue( candidate, out var alias ) ) candidates.Add( alias );

		GameMount.SoundBank bank = null;
		foreach ( var candidate in candidates )
		{
			bank = mount.FindBank( $"sounds/weapons/weapons_{candidate.ToLowerInvariant()}" );
			if ( bank is not null ) break;
		}

		if ( bank is null ) return;

		var names = bank.File.Samples.Where( x => x.Codec != FsbFile.Codec.Unknown ).Select( x => PakFile.Normalize( x.Name ) ).Distinct().ToList();
		string Path( string sample ) => mount.AssetPath( $"{bank.Folder}/{sample}.vsnd" );

		string[] never = { "tail", "dry", "reload", "reld", "silenc", "_tac_", "grenade", "cock", "pump", "select", "selct", "_sel_", "zoom", "melee", "spin", "burst" };
		string[] distant = { "3rd", "dist", "medium", "indoor", "_in_", "med_", "_left", "_right", "mono" };

		// A single shot cut out of a firing loop still has "loop" in its name; an actual loop doesn't say "single".
		var shots = names.Where( x => ( x.Contains( "fire" ) || x.Contains( "shot" ) || x.Contains( "single" ) || x.Contains( "_fp" ) )
			&& !never.Any( x.Contains ) && ( !x.Contains( "loop" ) || x.Contains( "single" ) ) ).ToList();
		var close = shots.Where( x => !distant.Any( x.Contains ) ).ToList();
		var own = close.Where( x => x.Contains( "fp" ) || x.Contains( "1st" ) ).ToList();
		if ( own.Count > 0 ) close = own;
		if ( close.Count == 0 ) close = shots;

		// A weapon that only has a firing loop still has the short tails that end each burst.
		if ( close.Count == 0 )
			close = names.Where( x => x.Contains( "tail" ) && x.Contains( "fp" ) && !x.Contains( "_in" ) && !distant.Any( x.Contains ) ).ToList();

		definition.FireSounds = close.OrderBy( x => x ).Take( 6 ).Select( Path ).ToList();
		definition.QuietFireSounds = names.Where( x => x.Contains( "silenc" ) && !distant.Any( x.Contains )
			&& !x.Contains( "tail" ) && !x.Contains( "tale" ) && !x.Contains( "burst" ) && !x.Contains( "loop" ) && !x.Contains( "close" ) )
			.OrderBy( x => x ).Take( 6 ).Select( Path ).ToList();
		definition.ReloadSounds = names.Where( x => ( x.Contains( "reload" ) || x.Contains( "reld" ) ) && !x.Contains( "gren" ) && !x.Contains( "fire" ) && !distant.Any( x.Contains ) )
			.OrderBy( x => x ).Take( 9 ).Select( Path ).ToList();

		string dry = names.FirstOrDefault( x => x.Contains( "dryfire" ) ) ?? names.FirstOrDefault( x => x.Contains( "dry" ) );
		if ( dry is not null ) definition.DrySound = Path( dry );
	}
}
