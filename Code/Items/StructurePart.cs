using System;
using Sandbox;

namespace CrysisMount.Items;

/// <summary>
/// One piece of something the game builds out of jointed parts: a wall panel, a roof sheet, a fence board.
/// It holds until it has taken enough damage, then comes loose and falls.
/// </summary>
[Title( "Structure Part" ), Category( "Crysis Mount" ), Icon( "foundation" )]
public sealed class StructurePart : Component, Component.IDamageable
{
	[Property] public float Health { get; set; } = 30f;

	bool _loose;

	void IDamageable.OnDamage( in DamageInfo damage )
	{
		if ( IsProxy || _loose ) return;

		Health -= damage.Damage;
		if ( Health > 0f ) return;

		var from = damage.Position == default ? WorldPosition : damage.Position;
		ComeLoose( from, MathF.Min( damage.Damage, 200f ) );
	}

	/// <summary>Let go of the structure and fall, pushed away from where the blow landed.</summary>
	public void ComeLoose( Vector3 from, float force )
	{
		if ( _loose ) return;
		_loose = true;

		var renderer = Components.Get<ModelRenderer>();
		var centre = renderer.IsValid() && renderer.Model.IsValid() ? WorldTransform.PointToWorld( renderer.Model.Bounds.Center ) : WorldPosition;

		// Standing, it was stood against as its own triangles, which a moving body cannot be: it falls as one solid shape.
		var collider = Components.Get<ModelCollider>();
		if ( collider.IsValid() && renderer.IsValid() && renderer.Model.IsValid() ) collider.Model = renderer.Model;

		var body = Components.GetOrCreate<Rigidbody>();
		body.Velocity = ( ( centre - from ).Normal + Vector3.Up * 0.25f ) * ( 60f + force * 1.5f );
		body.AngularVelocity = Vector3.Random * 3f;

		// What rested on this piece goes with it: anything of the same structure sitting right above.
		if ( !GameObject.Parent.IsValid() ) return;
		foreach ( var sibling in GameObject.Parent.Children )
		{
			if ( sibling == GameObject ) continue;
			var other = sibling.Components.Get<StructurePart>();
			var shown = sibling.Components.Get<ModelRenderer>();
			if ( !other.IsValid() || other._loose || !shown.IsValid() || !shown.Model.IsValid() ) continue;

			var theirs = sibling.WorldTransform.PointToWorld( shown.Model.Bounds.Center );
			var offset = theirs - centre;
			if ( offset.z > 20f && offset.WithZ( 0f ).Length < 70f && Random.Shared.Float() < 0.5f )
				other.ComeLoose( from, force * 0.3f );
		}
	}
}
