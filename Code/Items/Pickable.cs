using System;
using Sandbox;

namespace CrysisMount.Items;

/// <summary>
/// Something the game lets the suit's off hand take up and throw (its entity's bPickable). The model says where it
/// is held and with how many hands: its grab_onehanded or grab_twohanded helper (offhand.xml, its pickable types).
/// </summary>
[Title( "Pickable" ), Category( "Crysis Mount" ), Icon( "pan_tool" )]
public sealed class Pickable : Component, Component.IPressable
{
	/// <summary>Where the hand holds it, on the thing itself.</summary>
	public Transform Grip { get; private set; } = global::Transform.Zero;

	/// <summary>Held in both arms rather than the off hand alone.</summary>
	public bool TwoHanded { get; private set; }

	/// <summary>The bounds of its model, in its own space.</summary>
	public BBox Shape { get; private set; }

	/// <summary>What it weighs, in kilograms, for how far it goes when thrown.</summary>
	public float Mass => GetComponent<Rigidbody>() is { } body && body.IsValid() ? MathF.Max( body.Mass, 0.1f ) : 5f;

	protected override void OnStart() => FindGrip();

	void FindGrip()
	{
		var renderer = GetComponent<ModelRenderer>();
		var model = renderer?.Model;
		if ( model is null ) return;
		Shape = model.Bounds;

		foreach ( var (name, both) in new[] { ("grab_onehanded_01", false), ("grab_twohanded_01", true) } )
		{
			var at = model.GetAttachment( name );
			if ( at is null ) continue;
			Grip = at.Value.WithScale( 1f );
			TwoHanded = both;
			return;
		}

		// Nothing marked on the model: held at its middle, in both arms if it is big.
		var bounds = model.Bounds;
		Grip = new Transform( bounds.Center );
		var size = bounds.Size * WorldScale;
		TwoHanded = MathF.Max( size.x, MathF.Max( size.y, size.z ) ) > 0.9f * GameMount.Scale;
	}

	// The suit shows the game's own pickup sign under the crosshair for it (ExoSuit.Interact): no tooltip of the sandbox's.
	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e ) => null;

	bool IPressable.CanPress( IPressable.Event e ) => Suit.ExoSuit.Of( e.Source?.GameObject )?.CanPickUp( this ) == true;

	bool IPressable.Press( IPressable.Event e ) => Suit.ExoSuit.Of( e.Source?.GameObject )?.PickUp( this ) == true;
}
