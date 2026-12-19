using Sandbox;

namespace CrysisMount.Weapons;

/// <summary>A part held on a bone of an animated model: it keeps its place on the bone as the bone moves.</summary>
[Title( "Bone Rider" ), Category( "Crysis Mount" ), Icon( "link" )]
public sealed class BoneRider : Component
{
	[Property] public SkinnedModelRenderer Renderer { get; set; }
	[Property] public string Bone { get; set; }

	/// <summary>Where the part sits relative to the bone.</summary>
	[Property] public global::Transform Offset { get; set; } = new global::Transform( Vector3.Zero, Rotation.Identity, 1f );

	/// <summary>Keep the part's own size, taking only where the bone is and which way it faces.</summary>
	[Property] public bool KeepScale { get; set; }

	protected override void OnPreRender()
	{
		if ( !Renderer.IsValid() || string.IsNullOrEmpty( Bone ) ) return;
		if ( AgainstModel() is not { } pose ) return;

		// The bone is read against its own model and set on the model where it is now. The bone's place in the
		// world is kept from before the model was last moved, and would leave the part a frame behind every turn.
		var placed = Renderer.WorldTransform.ToWorld( pose ).ToWorld( Offset );
		if ( KeepScale )
		{
			WorldPosition = placed.Position;
			WorldRotation = placed.Rotation;
		}
		else WorldTransform = placed;
	}

	/// <summary>The bone's pose in its model's own space, from its parents' poses as they are this frame.</summary>
	global::Transform? AgainstModel()
	{
		var bone = Renderer.Model?.Bones.GetBone( Bone );
		if ( bone is null ) return null;

		var pose = new global::Transform( Vector3.Zero, Rotation.Identity, 1f );
		for ( ; bone is not null; bone = bone.Parent )
		{
			if ( !Renderer.TryGetBoneTransformLocal( bone.Name, out var local ) ) return null;
			pose = local.ToWorld( pose );
		}
		return pose;
	}
}
