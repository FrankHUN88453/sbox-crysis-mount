using System;
using System.Linq;
using Sandbox;
using Sandbox.Mounting;

namespace CrysisMount.Items;

public enum SupplyKind
{
	/// <summary>Fills the magazines of the weapons being carried.</summary>
	Ammo,
	/// <summary>Restores health.</summary>
	Health,
	/// <summary>Recharges an exo suit.</summary>
	Energy,
}

/// <summary>
/// Something lying in the world that is used up by the first player who walks into it and has a use for it.
/// </summary>
[Title( "Supply Pickup" ), Category( "Crysis Mount" ), Icon( "inventory_2" )]
public sealed class SupplyPickup : Component
{
	[Property] public SupplyKind Kind { get; set; }
	[Property] public float Amount { get; set; } = 50f;
	[Property] public string Sound { get; set; }

	/// <summary>How close a player's feet have to come.</summary>
	[Property] public float Reach { get; set; } = 45f;

	protected override void OnFixedUpdate()
	{
		if ( IsProxy ) return;

		var player = Nearby( this, Reach );
		if ( player is null ) return;

		Give( player.GameObject, (int)Kind, Amount, Sound );
		GameObject.Destroy();
	}

	/// <summary>The first living player standing within reach of something lying on the ground.</summary>
	public static PlayerController Nearby( Component item, float reach )
	{
		var here = item.WorldPosition;
		foreach ( var player in item.Scene.GetAll<PlayerController>() )
		{
			var offset = player.WorldPosition - here;
			if ( offset.WithZ( 0f ).Length <= reach && MathF.Abs( offset.z ) <= reach + 40f ) return player;
		}

		return null;
	}

	[Rpc.Broadcast]
	static void Give( GameObject player, int kind, float amount, string sound )
	{
		// Health, magazines and suit energy all belong to the player's own client.
		if ( !player.IsValid() || player.IsProxy ) return;

		switch ( (SupplyKind)kind )
		{
			case SupplyKind.Ammo:
				foreach ( var weapon in player.Components.GetAll<BaseCombatWeapon>( FindMode.EverythingInSelfAndDescendants ) )
					weapon.Clip1 = weapon.ClipMaxSize;
				break;

			case SupplyKind.Health:
				Heal( player, amount );
				break;

			case SupplyKind.Energy:
				var suit = Suit.ExoSuit.Of( player );
				if ( suit.IsValid() ) suit.Energy = Suit.ExoSuit.MaxEnergy;
				break;
		}

		if ( !string.IsNullOrEmpty( sound ) )
		{
			var file = SoundFile.Load( sound );
			if ( file.IsValid() )
			{
				var handle = Sandbox.Sound.PlayFile( file, 0.9f, 1f );
				if ( handle.IsValid() ) handle.ListenLocal = true;
			}
		}
	}

	/// <summary>
	/// Whatever game this is mounted into keeps health in a component of its own: find the one with
	/// Health and MaxHealth numbers and top it up.
	/// </summary>
	static void Heal( GameObject player, float amount )
	{
		foreach ( var component in player.Components.GetAll<Component>( FindMode.EverythingInSelf ) )
		{
			var type = TypeLibrary.GetType( component.GetType() );
			var health = type?.GetProperty( "Health" );
			if ( health is null || health.PropertyType != typeof( float ) ) continue;

			float max = type.GetProperty( "MaxHealth" )?.GetValue( component ) is float value ? value : 100f;
			float now = (float)health.GetValue( component );
			health.SetValue( component, Math.Min( max, now + amount ) );
			return;
		}
	}
}

/// <summary>
/// A supply as something to spawn: one of the game's crate or box models with a pickup around it.
/// </summary>
public sealed class SupplyPrefab : ResourceLoader<GameMount>
{
	readonly string _title, _model, _sound;
	readonly SupplyKind _kind;
	readonly float _amount;

	SupplyPrefab( string title, string model, SupplyKind kind, float amount, string sound )
	{
		_title = title;
		_model = model;
		_kind = kind;
		_amount = amount;
		_sound = sound;
	}

	public static int AddAll( GameMount mount, MountContext context )
	{
		const string Sounds = "sounds/weapons/weapons_accessories/";
		var found = new System.Collections.Generic.List<(string Path, SupplyPrefab Loader)>();

		void Add( string path, string title, string model, SupplyKind kind, float amount, string sound )
		{
			if ( !mount.FileExists( model ) ) return;
			var loader = new SupplyPrefab( title, model, kind, amount, mount.AssetPath( Sounds + sound + ".vsnd" ) );
			loader.Tags.Add( "item" );
			found.Add( (path, loader) );
		}

		// Every ammunition box the game has becomes an ammunition pickup of its own.
		foreach ( var file in mount.FilesIn( "objects/library/pickups/ammo_box", ".cgf" ).OrderBy( x => x ) )
		{
			string name = System.IO.Path.GetFileNameWithoutExtension( file );
			if ( name.Contains( "_lod" ) || name.Contains( "pile" ) || name.Contains( "noproxy" ) ) continue;
			Add( $"items/{name}.prefab", Title( name ), file, SupplyKind.Ammo, 0f, "pickup_ammo_large_01" );
		}

		Add( "items/medical_kit.prefab", "Medical Kit", "objects/library/architecture/tutorial/medical_tool/medical_tool_static_lowres.cgf", SupplyKind.Health, 50f, "pickup_ammo_small_02" );
		Add( "items/medical_cabinet.prefab", "Medical Cabinet", "objects/library/architecture/aircraftcarrier/props/furniture/lockers/medical_cabinet.cgf", SupplyKind.Health, 100f, "pickup_ammo_small_02" );
		Add( "items/energy_cell.prefab", "Energy Cell", "objects/library/alien/level_specific_elements/maintenance/sewers/trooper_battery.cgf", SupplyKind.Energy, 100f, "pickup_explosive_01" );

		foreach ( var (path, loader) in found )
			context.Add( ResourceType.PrefabFile, path, loader );
		return found.Count;
	}

	static string Title( string file )
	{
		var words = file.Replace( "ammobox", "ammo box" ).Split( new[] { '_', ' ' }, StringSplitOptions.RemoveEmptyEntries );
		return string.Join( " ", words.Select( x => char.ToUpperInvariant( x[0] ) + x[1..] ) );
	}

	protected override object Load()
	{
		string modelPath = Host.AssetPath( GameMount.ModelPath( _model ) );
		var model = Model.Load( modelPath );

		var builder = new PrefabBuilder().WithName( Path )
			.WithMetadata( "Title", _title )
			.WithMetadata( "Group", Host.Title )
			.WithMetadata( "PreviewModel", modelPath );

		using ( builder.Scope() )
		{
			var root = new GameObject( false, _title );
			root.NetworkMode = NetworkMode.Object;
			root.Tags.Add( "nocollide_props" );

			new GameObject( root, true, "Model" ).AddComponent<ModelRenderer>().Model = model;

			var solid = root.AddComponent<BoxCollider>();
			solid.Center = model.Bounds.Center;
			solid.Scale = model.Bounds.Size;
			root.AddComponent<Rigidbody>();

			var pickup = root.AddComponent<SupplyPickup>();
			pickup.Reach = MathF.Max( model.Bounds.Size.x, model.Bounds.Size.y ) * 0.5f + 30f;
			pickup.Kind = _kind;
			pickup.Amount = _amount;
			pickup.Sound = _sound;
		}

		return builder.Create();
	}
}
