using Sandbox;
using Sandbox.Mounting;

namespace CrysisMount.Suit;

/// <summary>
/// Lying in the world, this puts an exo suit on the first player to walk into it.
/// </summary>
[Title( "Exo Suit Pickup" ), Category( "Crysis Mount" ), Icon( "shield" )]
public sealed class ExoSuitPickup : Component
{
	/// <summary>How close a player's feet have to come.</summary>
	[Property] public float Reach { get; set; } = 50f;

	protected override void OnFixedUpdate()
	{
		if ( IsProxy ) return;

		var player = Items.SupplyPickup.Nearby( this, Reach );
		if ( player is null ) return;

		Give( player.GameObject );
		GameObject.Destroy();
	}

	[Rpc.Broadcast]
	static void Give( GameObject player )
	{
		// Each client runs its own player's suit, so it is the wearer's client that creates it.
		if ( !player.IsValid() || player.IsProxy ) return;
		ExoSuit.Equip( player );
	}
}

/// <summary>
/// The suit as something to spawn: a case to walk into.
/// </summary>
public sealed class SuitPrefab : ResourceLoader<GameMount>
{
	/// <summary>
	/// What the pickup looks like - the first of these the installed game has.
	/// </summary>
	static readonly string[] Cases =
	{
		"objects/library/storage/crates/crate_plastic/crate_plastic_a.cgf",
		"objects/library/storage/military/ammo_box_small.cgf",
		"objects/library/props/misc/ammo_boxes/ammo_box_small.cgf",
	};

	public static void Add( MountContext context )
	{
		var loader = new SuitPrefab();
		loader.Tags.Add( "item" );
		context.Add( ResourceType.PrefabFile, "items/exosuit.prefab", loader );
	}

	protected override object Load()
	{
		string modelPath = null;
		foreach ( var candidate in Cases )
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

			var size = new Vector3( 24f, 24f, 16f );
			var center = Vector3.Up * 8f;

			if ( modelPath is not null )
			{
				var model = Model.Load( modelPath );
				new GameObject( root, true, "Case" ).AddComponent<ModelRenderer>().Model = model;
				size = model.Bounds.Size;
				center = model.Bounds.Center;
			}

			var solid = root.AddComponent<BoxCollider>();
			solid.Center = center;
			solid.Scale = size;
			root.AddComponent<Rigidbody>();

			root.AddComponent<ExoSuitPickup>().Reach = System.MathF.Max( size.x, size.y ) * 0.5f + 30f;
		}

		return builder.Create();
	}
}
