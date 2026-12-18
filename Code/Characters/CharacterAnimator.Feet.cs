using System;
using Sandbox;
using Sandbox.Npcs;

namespace CrysisMount.Characters;

/// <summary>
/// Feet on the ground, as the game's characters keep them: the animations are made on flat ground, so on a slope
/// the body is let down until the lower foot reaches its ground, and the higher leg bends at the knee to stand on
/// its own. Without it the uphill foot stands in the hillside.
/// </summary>
public sealed partial class CharacterAnimator
{
	/// <summary>How far the body may be let down to reach the lower foot's ground, and a foot lifted to its own.</summary>
	const float MostDrop = 20f;
	const float MostLift = 25f;

	/// <summary>How far a foot may tip to lie along sloping ground, in degrees.</summary>
	const float MostTilt = 35f;

	/// <summary>Further from the eye than this, nobody sees the feet: they are left as animated.</summary>
	const float FeetSeenWithin = 2500f;

	static readonly (string Thigh, string Calf, string Foot)[] Legs =
	{
		("bip01 l thigh", "bip01 l calf", "bip01 l foot"),
		("bip01 r thigh", "bip01 r calf", "bip01 r foot"),
	};

	float _drop, _restZ;
	bool _planted;

	protected override void OnPreRender()
	{
		if ( !Renderer.IsValid() ) return;

		var npc = GetComponent<BaseNpc>();
		bool wanted = npc.IsValid() && npc.Health > 0f && Hold is null && !npc.PhysicsCarrier.IsValid()
			&& Scene.Camera is not null && Scene.Camera.WorldPosition.Distance( WorldPosition ) < FeetSeenWithin;

		if ( !wanted || !PlantFeet() )
		{
			if ( _planted )
			{
				Renderer.ClearPhysicsBones();
				Renderer.LocalPosition = Renderer.LocalPosition.WithZ( _restZ );
				_planted = false;
			}
			_drop = 0f;
		}
	}

	float GroundBelow( Vector3 at ) => GroundBelow( at, out _ );

	float GroundBelow( Vector3 at, out Vector3 normal )
	{
		var hit = Scene.Trace.Ray( at + Vector3.Up * 40f, at - Vector3.Up * 80f )
			.IgnoreGameObjectHierarchy( GameObject )
			.WithoutTags( "npc", "player", "trigger", "ragdoll", "debris" )
			.Run();
		normal = hit.Hit ? hit.Normal : Vector3.Up;
		return hit.Hit ? hit.EndPosition.z : float.NaN;
	}

	bool PlantFeet()
	{
		var r = Renderer;
		if ( !_planted ) _restZ = r.LocalPosition.z;
		float rootGround = GroundBelow( WorldPosition );
		if ( float.IsNaN( rootGround ) ) return false;

		Span<Transform> hip = stackalloc Transform[2], knee = stackalloc Transform[2], ankle = stackalloc Transform[2];
		Span<float> ground = stackalloc float[2];
		Span<Vector3> slope = stackalloc Vector3[2];
		for ( int i = 0; i < 2; i++ )
		{
			if ( !r.TryGetBoneTransformAnimation( Legs[i].Thigh, out hip[i] ) || !r.TryGetBoneTransformAnimation( Legs[i].Calf, out knee[i] )
				|| !r.TryGetBoneTransformAnimation( Legs[i].Foot, out ankle[i] ) ) return false;
			ground[i] = GroundBelow( ankle[i].Position, out slope[i] );
			if ( float.IsNaN( ground[i] ) ) ground[i] = rootGround;
		}

		// The body goes down as far as the lower foot's ground lies under where the body stands. Feet a step or a
		// ledge apart are no slope: the body stays as it stands rather than hang one leg into the rock.
		float want = Math.Clamp( MathF.Min( ground[0], ground[1] ) - rootGround, -MostDrop, 0f );
		if ( MathF.Abs( ground[0] - ground[1] ) > MostDrop + MostLift ) want = 0f;
		float before = _drop;
		_drop = _drop.LerpTo( want, MathF.Min( 1f, Time.Delta * 10f ) );
		r.LocalPosition = r.LocalPosition.WithZ( _restZ + _drop );
		var down = Vector3.Up * ( _drop - before );

		var toModel = r.WorldTransform;
		for ( int i = 0; i < 2; i++ )
		{
			// What the animation reads this frame was posed before the body came down by the change just made.
			var h = hip[i].Position + down;
			var k = knee[i].Position + down;
			var a = ankle[i].Position + down;

			// The ankle stands as high over its own ground as the animation has it over the body's.
			float sole = a.z - _drop - rootGround;
			float raise = MathF.Min( ground[i] + sole - a.z, MostLift );

			// A foot on its ground lies along it; one lifted in a step keeps the angle it is animated at.
			var footRotation = ankle[i].Rotation;
			if ( a.z + MathF.Max( raise, 0f ) - ( ground[i] + sole ) < 4f && sole < 16f )
			{
				var tilt = Rotation.FromToRotation( Vector3.Up, slope[i] );
				float angle = Vector3.GetAngle( Vector3.Up, slope[i] );
				if ( angle > MostTilt ) tilt = Rotation.Slerp( Rotation.Identity, tilt, MostTilt / angle );
				footRotation = tilt * footRotation;
			}

			if ( raise <= 0.25f ) { Pose( toModel, Legs[i], hip[i].WithPosition( h ), knee[i].WithPosition( k ), new Transform( a, footRotation, ankle[i].Scale ) ); continue; }

			var target = a + Vector3.Up * raise;
			float upper = h.Distance( k ), lower = k.Distance( a );
			var reach = target - h;
			float d = Math.Clamp( reach.Length, 1f, upper + lower - 0.5f );
			var along = reach.Normal;

			// The knee bends the way it already points.
			var bend = ( k - h ) - along * Vector3.Dot( k - h, along );
			if ( bend.Length < 0.01f ) bend = WorldRotation.Forward;
			bend = bend.Normal;

			float x = ( upper * upper - lower * lower + d * d ) / ( 2f * d );
			float y = MathF.Sqrt( MathF.Max( upper * upper - x * x, 0f ) );
			var newKnee = h + along * x + bend * y;
			var newAnkle = h + along * d;

			var thighTurn = Rotation.FromToRotation( ( k - h ).Normal, ( newKnee - h ).Normal );
			var calfRotation = thighTurn * knee[i].Rotation;
			var calfTurn = Rotation.FromToRotation( thighTurn * ( a - k ).Normal, ( newAnkle - newKnee ).Normal );

			Pose( toModel, Legs[i],
				new Transform( h, thighTurn * hip[i].Rotation, hip[i].Scale ),
				new Transform( newKnee, calfTurn * calfRotation, knee[i].Scale ),
				new Transform( newAnkle, footRotation, ankle[i].Scale ) );
		}

		_planted = true;
		return true;
	}

	void Pose( Transform toModel, (string Thigh, string Calf, string Foot) leg, Transform thigh, Transform calf, Transform foot )
	{
		Renderer.SetBoneTransform( leg.Thigh, toModel.ToLocal( thigh ) );
		Renderer.SetBoneTransform( leg.Calf, toModel.ToLocal( calf ) );
		Renderer.SetBoneTransform( leg.Foot, toModel.ToLocal( foot ) );
	}
}
