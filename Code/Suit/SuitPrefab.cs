using System.Linq;
using Sandbox;
using Sandbox.Mounting;

namespace CrysisMount.Suit;

/// <summary>
/// The exo suit as something carried: nobody has one until they ask for it. It sits among the weapons,
/// and while it is in someone's inventory they wear it; dropping it takes it off again.
/// </summary>
[Title( "Exo Suit Item" ), Category( "Crysis Mount" ), Icon( "shield" )]
public sealed class ExoSuitItem : BaseCombatWeapon
{
	// It is listed and handed out with the weapons, which is why it is one in name; there is nothing to fire.
	public override bool CanPrimaryAttack() => false;

	protected override void OnAdded( BaseInventoryComponent inventory )
	{
		base.OnAdded( inventory );
		SetWorn( Wearer( inventory ), true );
	}

	protected override void OnRemoved( BaseInventoryComponent inventory )
	{
		SetWorn( Wearer( inventory ), false );
		base.OnRemoved( inventory );
	}

	static GameObject Wearer( BaseInventoryComponent inventory )
	{
		if ( !inventory.IsValid() ) return null;
		var player = inventory.GameObject.Components.Get<PlayerController>( FindMode.EverythingInSelfAndAncestors );
		return player.IsValid() ? player.GameObject : inventory.GameObject;
	}

	[Rpc.Broadcast]
	static void SetWorn( GameObject player, bool worn )
	{
		// Each client runs its own player's suit, so it is the wearer's client that puts it on or takes it off.
		if ( !player.IsValid() || player.IsProxy ) return;

		if ( worn )
		{
			ExoSuit.Equip( player );
			return;
		}

		var suit = player.Components.Get<ExoSuit>();
		if ( suit.IsValid() ) suit.Destroy();
	}
}

/// <summary>
/// The suit as something to ask for, listed with the weapons.
/// </summary>
public sealed class SuitPrefab : ResourceLoader<GameMount>
{
	/// <summary>
	/// What the item looks like lying in the world and in the list - the first of these the installed game has.
	/// </summary>
	static readonly string[] Looks =
	{
		"objects/characters/human/us/nanosuit/nanosuit_us.chr",
		"objects/characters/human/us/nanosuit/nanosuit_us_upper.chr",
		"objects/library/storage/crates/crate_plastic/crate_plastic_a.cgf",
		"objects/library/storage/military/ammo_box_small.cgf",
	};

	public static void Add( MountContext context )
	{
		var loader = new SuitPrefab();
		loader.Tags.Add( "weapon" );
		context.Add( ResourceType.PrefabFile, "weapons/exosuit.prefab", loader );
	}

	protected override object Load()
	{
		string modelPath = null;
		foreach ( var candidate in Looks )
		{
			if ( !Host.FileExists( candidate ) ) continue;
			modelPath = Host.AssetPath( GameMount.ModelPath( candidate ) );
			break;
		}

		var builder = new PrefabBuilder().WithName( Path )
			.WithMetadata( "Title", "Exo Suit" )
			.WithMetadata( "Group", Host.Title );
		if ( modelPath is not null ) builder = builder.WithMetadata( "PreviewModel", modelPath );

		using ( builder.Scope() )
		{
			var root = new GameObject( false, "Exo Suit" );
			root.NetworkMode = NetworkMode.Object;
			root.Tags.Add( "nocollide_props" );

			var size = new Vector3( 24f, 24f, 16f );
			var center = Vector3.Up * 8f;

			if ( modelPath is not null )
			{
				var model = Model.Load( modelPath );
				if ( model.IsValid() && !model.IsError )
				{
					new GameObject( root, true, "Pickup model" ).AddComponent<ModelRenderer>().Model = model;
					size = model.Bounds.Size;
					center = model.Bounds.Center;
				}
			}

			var solid = root.AddComponent<BoxCollider>();
			solid.Center = center;
			solid.Scale = size;
			root.AddComponent<Rigidbody>();

			var item = root.AddComponent<ExoSuitItem>();
			item.DisplayName = "Exo Suit";
			item.PreferredSlot = 5;
			item.UsesAmmo = false;
			item.UsesClips = false;
		}

		return builder.Create();
	}
}
