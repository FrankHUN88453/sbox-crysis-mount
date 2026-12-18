using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Sandbox;
using CrysisMount.Effects;
using CrysisMount.Formats;

namespace CrysisMount.Weapons;

/// <summary>
/// One of the game's hand grenades as its ammunition file describes it (scripts/entities/items/xml/ammo), with the
/// damage and throw of the off hand's fire mode for it (scripts/entities/items/xml/offhand.xml).
/// </summary>
public sealed class GrenadeKind
{
	/// <summary>The grenades the off hand throws, in the order it offers them.</summary>
	public static readonly string[] Thrown = { "explosivegrenade", "flashbang", "smokegrenade" };

	public string Ammo = "";
	/// <summary>Speed (metres a second) and pull downwards (metres a second each second) of a throw.</summary>
	public float Speed = 20f, Gravity = 9.8f;
	/// <summary>Below this speed (metres a second) a grenade stops bouncing and lies still.</summary>
	public float MinBounce = 1f;
	/// <summary>How long it burns before it goes off (or, for smoke, before it is spent).</summary>
	public float Life = 4f;
	/// <summary>Reach of the blast in metres, and the hurt at its middle.</summary>
	public float Radius, Damage;
	/// <summary>How much harder a throw gets for holding it, at most, and over how many seconds.</summary>
	public float HoldMax = 1f, HoldDuration = 1f;
	public string Model = "", TrailEffect = "", BlastEffect = "", BlastSound = "";
	/// <summary>How many the wearer can carry, from the player's own script.</summary>
	public int Capacity = 3;

	static readonly Dictionary<string, GrenadeKind> _kinds = new( StringComparer.OrdinalIgnoreCase );

	public static GrenadeKind For( string ammo )
	{
		if ( string.IsNullOrEmpty( ammo ) ) return null;
		lock ( _kinds )
		{
			if ( _kinds.TryGetValue( ammo, out var known ) ) return known;
			var kind = Read( ammo );
			_kinds[ammo] = kind;
			return kind;
		}
	}

	static float Number( string text, float fallback ) =>
		float.TryParse( text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v ) ? v : fallback;

	static GrenadeKind Read( string ammo )
	{
		var mount = GameMount.Current;
		var data = mount?.ReadFile( $"scripts/entities/items/xml/ammo/{ammo.ToLowerInvariant()}.xml" );
		if ( data is null ) return null;

		var kind = new GrenadeKind { Ammo = ammo };
		try
		{
			var root = XmlNode.Parse( data );
			var physics = root.Child( "physics" );
			var blast = root.Child( "explosion" );
			kind.Speed = Number( physics?.Param( "speed" ), 20f );
			var gravity = ( physics?.Param( "gravity" ) ?? "" ).Split( ',' );
			if ( gravity.Length == 3 ) kind.Gravity = -Number( gravity[2], -9.8f );
			kind.MinBounce = Number( physics?.Param( "min_bounce_speed" ), 1f );
			kind.Life = Number( root.Child( "params" )?.Param( "lifetime" ), 4f );
			kind.Model = root.Child( "geometry" )?.Child( "firstperson" )?.Get( "name" ) ?? "";
			kind.TrailEffect = root.Child( "trail" )?.Param( "effect" ) ?? "";
			kind.Radius = Number( blast?.Param( "max_radius" ), 0f );

			// An explosion that names no effect of its own is shown by the game's grenade blast for its kind.
			string named = blast?.Param( "effect" );
			kind.BlastEffect = !string.IsNullOrEmpty( named ) ? named
				: blast?.Param( "type" ) == "frag" ? "explosions.Grenade_terrain.explosion" : "";

			// The damage and the throw come with the off hand's fire mode that throws it.
			var offhand = mount.ReadFile( "scripts/entities/items/xml/offhand.xml" );
			if ( offhand is not null )
			{
				foreach ( var mode in XmlNode.Parse( offhand ).Descendants( "firemode" ) )
				{
					var fire = mode.Child( "fire" );
					if ( !string.Equals( fire?.Param( "ammo_type" ), ammo, StringComparison.OrdinalIgnoreCase ) ) continue;
					kind.Damage = Number( fire.Param( "damage" ), 0f );
					kind.HoldMax = Number( fire.Param( "hold_max_scale" ), 1f );
					kind.HoldDuration = Number( fire.Param( "hold_duration" ), 1f );
					break;
				}
			}

			// How many the player carries, from the first table of the player's own script that lists it.
			var script = mount.ReadFile( "scripts/entities/actor/player.lua" );
			if ( script is not null )
			{
				var found = Regex.Match( System.Text.Encoding.UTF8.GetString( script ), $@"\b{Regex.Escape( ammo )}\s*=\s*(\d+)", RegexOptions.IgnoreCase );
				if ( found.Success ) kind.Capacity = int.Parse( found.Groups[1].Value );
			}

			if ( kind.Radius > 0f && kind.Damage > 0f )
			{
				var bank = mount.FindBank( "sounds/physics/physics_scar_grenade_explosion" ) ?? mount.FindBank( "sounds/physics/physics_explosions_missiles" );
				var sample = bank?.File.Samples.Where( x => x.Codec != FsbFile.Codec.Unknown ).Select( x => PakFile.Normalize( x.Name ) )
					.Where( x => !x.Contains( "dist" ) && !x.Contains( "far" ) && !x.Contains( "water" ) )
					.OrderBy( x => x.Contains( "close" ) || x.Contains( "near" ) ? 0 : 1 ).ThenBy( x => x ).FirstOrDefault();
				if ( sample is not null ) kind.BlastSound = mount.AssetPath( $"{bank.Folder}/{sample}.vsnd" );
			}
		}
		catch ( Exception e )
		{
			Log.Warning( $"Crysis: couldn't read the grenade {ammo}: {e.Message}" );
		}
		return kind;
	}

	/// <summary>What the game calls it, from its own texts.</summary>
	public string Title => Hud.GameTexts.Find( Ammo )?.Trim() ?? Ammo.ToUpperInvariant();
}

/// <summary>
/// A hand grenade in flight or lying where it came to rest: it falls, bounces off what it hits until it is too slow
/// to, and goes off when its time is up, as the game's ammunition file says.
/// </summary>
[Title( "Mounted Grenade" ), Category( "Crysis Mount" ), Icon( "brightness_high" )]
public sealed class MountedGrenade : Component
{
	/// <summary>Every grenade in the scene that hasn't gone off yet.</summary>
	public static readonly List<MountedGrenade> Live = new();

	[Property, Sync] public string Ammo { get; set; } = "explosivegrenade";
	[Property, Sync] public Vector3 Velocity { get; set; }
	[Property] public GameObject Instigator { get; set; }

	public GrenadeKind Kind => GrenadeKind.For( Ammo );

	/// <summary>Seconds left before it goes off.</summary>
	public float Left => ( Kind?.Life ?? 4f ) - _thrown;

	TimeSince _thrown;
	bool _resting, _done, _trailing, _smoking;

	protected override void OnEnabled()
	{
		_thrown = 0;
		Live.Add( this );
	}

	protected override void OnDisabled() => Live.Remove( this );

	protected override void OnUpdate()
	{
		var kind = Kind;
		if ( kind is null ) return;

		if ( !_trailing && !string.IsNullOrEmpty( kind.TrailEffect ) && kind.Damage > 0f )
		{
			_trailing = true;
			EffectPlayer.Play( kind.TrailEffect, WorldPosition, WorldRotation, GameObject, false, kind.Life, 1f, kind.Life );
		}

		// Smoke pours out once the grenade has come down, for as long as it lasts.
		if ( !_smoking && kind.Damage <= 0f && kind.Radius <= 0f && !string.IsNullOrEmpty( kind.TrailEffect ) && ( _resting || _thrown > 1.5f ) )
		{
			_smoking = true;
			float left = MathF.Max( 1f, Left );
			EffectPlayer.Play( kind.TrailEffect, WorldPosition, Rotation.LookAt( Vector3.Up ), GameObject, false, left, 1f, left );
		}

		if ( !_resting && Velocity.Length > 1f ) WorldRotation *= Rotation.From( 720f * Time.Delta, 540f * Time.Delta, 0f );
	}

	protected override void OnFixedUpdate()
	{
		if ( IsProxy || _done ) return;
		var kind = Kind;
		if ( kind is null ) { GameObject.Destroy(); return; }

		if ( _thrown >= kind.Life )
		{
			GoOff( kind );
			return;
		}
		if ( _resting ) return;

		float step = Time.Delta;
		Velocity += Vector3.Down * kind.Gravity * GameMount.Scale * step;
		var next = WorldPosition + Velocity * step;

		var trace = Scene.Trace.Ray( WorldPosition, next ).Radius( 0.125f * GameMount.Scale ).WithoutTags( "trigger", "viewmodel", "effect", "player" );
		if ( Instigator.IsValid() && _thrown < 0.3f ) trace = trace.IgnoreGameObjectHierarchy( Instigator );
		var hit = trace.Run();
		if ( !hit.Hit )
		{
			WorldPosition = next;
			return;
		}

		// Off what it hit: the push into the surface turned round and much of it lost, the slide along it slowed.
		var normal = hit.Normal;
		float into = Vector3.Dot( Velocity, normal );
		var along = Velocity - normal * into;
		Velocity = along * 0.7f - normal * into * 0.35f;
		WorldPosition = hit.HitPosition + normal * 0.5f;

		if ( Velocity.Length < kind.MinBounce * GameMount.Scale && normal.z > 0.5f )
		{
			Velocity = Vector3.Zero;
			_resting = true;
		}
	}

	void GoOff( GrenadeKind kind )
	{
		_done = true;
		if ( kind.Radius > 0f && kind.Damage > 0f )
		{
			MountedRocket.Detonate( Scene, WorldPosition + Vector3.Up * 4f, Vector3.Up, kind.Radius * GameMount.Scale, kind.Damage, Instigator, GameObject, kind.BlastEffect, kind.BlastSound );
		}
		else if ( !string.IsNullOrEmpty( kind.BlastEffect ) )
		{
			EffectPlayer.Play( kind.BlastEffect, WorldPosition, Rotation.LookAt( Vector3.Up ) );
		}
		GameObject.Destroy();
	}

	/// <summary>Throw one of the game's grenades from a point, along a way, at a share of its full throw.</summary>
	public static void Throw( Scene scene, string ammo, Vector3 from, Vector3 direction, float strength, GameObject instigator )
	{
		var kind = GrenadeKind.For( ammo );
		if ( kind is null || !scene.IsValid() ) return;

		var go = new GameObject( true, "Grenade" );
		go.WorldPosition = from;
		go.WorldRotation = Rotation.LookAt( direction );
		go.Tags.Add( "effect" );

		if ( !string.IsNullOrEmpty( kind.Model ) && GameMount.Current is not null )
		{
			var model = Model.Load( GameMount.Current.AssetPath( GameMount.ModelPath( PakFile.Normalize( kind.Model ) ) ) );
			if ( model.IsValid() && !model.IsError ) go.AddComponent<ModelRenderer>().Model = model;
		}

		var grenade = go.AddComponent<MountedGrenade>();
		grenade.Ammo = ammo;
		grenade.Velocity = direction.Normal * kind.Speed * strength * GameMount.Scale;
		grenade.Instigator = instigator;
		go.NetworkSpawn();
	}
}
