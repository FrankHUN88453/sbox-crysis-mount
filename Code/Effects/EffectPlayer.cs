using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace CrysisMount.Effects;

/// <summary>
/// Removes a played effect once its last particle has gone.
/// </summary>
public sealed class EffectExpiry : Component
{
	[Property] public float After { get; set; } = 1f;

	TimeSince _born;

	protected override void OnStart() => _born = 0;

	protected override void OnUpdate()
	{
		if ( _born > After ) GameObject.Destroy();
	}
}

/// <summary>
/// A small solid piece thrown by an effect: it flies, falls, and comes to rest on whatever it lands on.
/// </summary>
public sealed class EffectDebris : Component
{
	[Property] public Vector3 Velocity { get; set; }
	[Property] public float Gravity { get; set; } = 386f;
	[Property] public Angles Spin { get; set; }

	bool _resting;

	protected override void OnUpdate()
	{
		if ( _resting ) return;

		float step = Math.Min( Time.Delta, 0.05f );
		Velocity += Vector3.Down * Gravity * step;
		var next = WorldPosition + Velocity * step;

		var trace = Scene.Trace.Ray( WorldPosition, next ).WithoutTags( "player", "viewmodel", "trigger" ).Run();
		if ( trace.Hit )
		{
			// One bounce off anything steep or fast, then it stays where it is.
			if ( Velocity.Length > 120f )
			{
				Velocity = Vector3.Reflect( Velocity, trace.Normal ) * 0.3f;
				WorldPosition = trace.HitPosition + trace.Normal * 0.3f;
				return;
			}

			WorldPosition = trace.HitPosition + trace.Normal * 0.3f;
			_resting = true;
			return;
		}

		WorldPosition = next;
		WorldRotation *= Rotation.From( Spin * step );
	}
}

/// <summary>
/// Plays the mounted game's particle effects with this engine's particles. What is carried over is what
/// both sides have a notion of: sprite sheets, counts, lifetimes, sizes, speeds, colours and fades.
/// Refraction, lights and anything driven by the game's own shaders is left out.
/// </summary>
public static class EffectPlayer
{
	const float Metre = 39.37f;

	/// <summary>How long an emitter the game leaves running for ever is kept going, for the effect being built.</summary>
	static float Sustain = 1.5f;

	/// <summary>
	/// Play an effect by the name the game's scripts use for it. Returns the object holding it, or null
	/// when the effect isn't there or has nothing this can draw.
	/// </summary>
	public static GameObject Play( string name, Vector3 position, Rotation rotation, GameObject follow = null, bool overlay = false, float longest = 4f, float scale = 1f, float sustain = 1.5f )
	{
		if ( Application.IsDedicatedServer ) return null;

		var mount = GameMount.Current;
		var effect = mount?.FindEffect( name );
		if ( effect is null ) return null;

		var root = new GameObject( true, name );
		root.NetworkMode = NetworkMode.Never;
		root.Flags |= GameObjectFlags.NotSaved;
		if ( follow.IsValid() ) root.SetParent( follow, true );
		root.WorldPosition = position;
		root.WorldRotation = rotation;

		float life = 0f;
		Sustain = sustain;
		Build( mount, effect, root, overlay, scale, longest, ref life );
		if ( root.Children.Count == 0 )
		{
			root.Destroy();
			return null;
		}

		root.AddComponent<EffectExpiry>().After = Math.Min( longest, life ) + 0.1f;
		return root;
	}

	/// <summary>Read an effect and its images ahead of time, so the first time it plays doesn't stall.</summary>
	public static void Preload( string name )
	{
		var mount = GameMount.Current;
		var effect = mount?.FindEffect( name );
		if ( effect is not null ) Preload( mount, effect );
	}

	static void Preload( GameMount mount, EffectLayer layer )
	{
		if ( !layer.Enabled ) return;
		if ( layer.Texture is not null ) mount.LoadTiles( layer.Texture, layer.TilesAcross, layer.TilesDown );
		foreach ( var child in layer.Children ) Preload( mount, child );
	}

	/// <summary>
	/// The pool an effect leaves where what it pours lands: the picture and size (metres) of its first live layer
	/// laid on the ground there, or null when it leaves none.
	/// </summary>
	public static (Texture Picture, float Size, float Life, Color Tint)? Landing( string name )
	{
		var mount = GameMount.Current;
		var effect = mount?.FindEffect( name );
		return effect is null ? null : Landing( mount, effect, false );
	}

	static (Texture Picture, float Size, float Life, Color Tint)? Landing( GameMount mount, EffectLayer layer, bool under )
	{
		if ( layer.OnlyUnderwater ) return null;
		if ( under && layer.OnLanding && layer.OnGround && layer.Enabled && layer.Texture is not null
			&& mount.LoadTiles( layer.Texture, 1, 1 ) is { Length: > 0 } tiles && tiles[0] is not null )
			return (tiles[0], layer.Size.Base, layer.Life.Base, layer.Tint);
		// Only under a layer that is itself drawn: a switched-off pour leaves no pool.
		foreach ( var child in layer.Children )
			if ( Landing( mount, child, layer.Draws ) is { } found ) return found;
		return null;
	}

	static void Build( GameMount mount, EffectLayer layer, GameObject parent, bool overlay, float scale, float longest, ref float life )
	{
		// A layer switched off draws nothing itself, but the layers under it stand or fall by their own switch:
		// many effects are a switched-off holder with live layers inside.
		// What the game shows only under water, with all that hangs under it, is left out: effects here play in the air.
		if ( layer.OnlyUnderwater ) return;
		// What is made where the particles land is not made at the start; see Landing.
		if ( layer.OnLanding ) return;
		if ( layer.Draws ) Add( mount, layer, parent, overlay, scale, longest, ref life );
		foreach ( var child in layer.Children ) Build( mount, child, parent, overlay, scale, longest, ref life );
	}

	static void Add( GameMount mount, EffectLayer layer, GameObject parent, bool overlay, float scale, float longest, ref float life )
	{
		Texture[] tiles = null;
		Model model = null;
		if ( layer.Texture is not null )
		{
			tiles = mount.LoadTiles( layer.Texture, layer.TilesAcross, layer.TilesDown );
			if ( tiles is null || tiles.Length == 0 ) return;
		}
		else
		{
			if ( !mount.FileExists( layer.Geometry ) ) return;
			model = Model.Load( mount.AssetPath( GameMount.ModelPath( layer.Geometry ) ) );
			if ( !model.IsValid() || model.IsError ) return;
		}

		// A particle the game shows for a single frame still has to last long enough to be seen here.
		float lifetime = Math.Clamp( layer.Life.Base, 0.04f, 20f );
		float shortest = Math.Clamp( layer.Life.Low, 0.04f, lifetime );
		int count = Math.Clamp( (int)MathF.Ceiling( layer.Count ), 1, 48 );

		// Solid pieces - spent cases, chips of stone - are thrown as small objects of their own.
		if ( model is not null )
		{
			float kept = Math.Min( lifetime, longest );
			for ( int i = 0; i < Math.Min( count, 8 ); i++ )
			{
				var piece = new GameObject( parent, true, layer.Name ?? "piece" );
				// However big the file says, a spent case is never longer than a finger.
				float longestSide = MathF.Max( model.Bounds.Size.x, MathF.Max( model.Bounds.Size.y, model.Bounds.Size.z ) );
				float size = Math.Clamp( layer.Size.Base, 0.05f, 4f ) * scale;
				if ( longestSide > 0.01f ) size = MathF.Min( size, 2.8f / longestSide );
				piece.LocalScale = size;
				piece.WorldRotation = parent.WorldRotation * Rotation.From( Random.Shared.Float( -20f, 20f ), Random.Shared.Float( -20f, 20f ), Random.Shared.Float( 0f, 360f ) );

				var shown = piece.AddComponent<ModelRenderer>();
				shown.Model = model;
				if ( overlay )
				{
					shown.RenderOptions.Game = false;
					shown.RenderOptions.Overlay = true;
				}

				float spread = Math.Clamp( layer.EmitAngle, 0f, 60f );
				var direction = parent.WorldRotation * Rotation.From( Random.Shared.Float( -spread, spread ), Random.Shared.Float( -spread, spread ), 0f );
				var thrown = piece.AddComponent<EffectDebris>();
				thrown.Velocity = direction.Forward * Random.Shared.Float( layer.Speed.Low, layer.Speed.Base ) * Metre * scale;
				thrown.Gravity = ( layer.Gravity == 0f ? 1f : layer.Gravity ) * 9.81f * Metre;
				thrown.Spin = new Angles( Random.Shared.Float( -700f, 700f ), Random.Shared.Float( -700f, 700f ), Random.Shared.Float( -300f, 300f ) );
			}

			life = Math.Max( life, kept );
			return;
		}

		var go = new GameObject( parent, true, layer.Name ?? "layer" );
		var effect = go.AddComponent<ParticleEffect>();
		effect.Lifetime = new ParticleFloat( shortest, lifetime );
		effect.Space = layer.Relative ? ParticleEffect.SimulationSpace.Local : ParticleEffect.SimulationSpace.World;
		effect.ApplyColor = true;
		effect.ApplyAlpha = true;
		effect.ApplyShape = true;
		effect.ApplyRotation = true;
		effect.Scale = Shape( layer.Size, ( model is null ? Metre : 1f ) * scale );

		// Smoke is lit and softened by the game's own shaders; drawn plainly it has to be thinner to read the same.
		effect.Alpha = Shape( layer.Alpha, layer.Additive || model is not null ? 1f : 0.3f );
		effect.Gradient = Tint( layer );
		effect.StartVelocity = new ParticleFloat( layer.Speed.Low * Metre * scale, layer.Speed.Base * Metre * scale );
		effect.Damping = layer.Drag;
		if ( layer.RandomAngle > 0f ) effect.Roll = new ParticleFloat( 0f, layer.RandomAngle );
		if ( layer.Stretch > 0f ) effect.Stretch = 1f + layer.Stretch;

		if ( layer.Gravity != 0f )
		{
			effect.Force = true;
			effect.ForceSpace = ParticleEffect.SimulationSpace.World;
			effect.ForceDirection = Vector3.Down * 9.81f * Metre * layer.Gravity;
			effect.ForceScale = 1f;
		}

		var emitter = go.AddComponent<ParticleConeEmitter>();
		emitter.ConeAngle = Math.Clamp( layer.EmitAngle, 1f, 180f );
		emitter.ConeNear = 0f;
		emitter.ConeFar = Math.Max( 0.5f, layer.Offset * Metre * scale );
		emitter.Loop = false;
		emitter.DestroyOnEnd = false;
		emitter.Delay = layer.SpawnDelay;

		float emitting = 0f;
		if ( layer.Continuous )
		{
			emitting = Math.Min( layer.EmitterLife > 0f ? layer.EmitterLife : Sustain, longest );
			emitter.Rate = Math.Min( count / lifetime, 60f );
			emitter.Burst = 0f;
			emitter.Duration = emitting;
			effect.MaxParticles = Math.Clamp( (int)( emitter.Rate.ConstantValue * lifetime ) + 2, 2, 96 );
		}
		else
		{
			emitter.Burst = count;
			emitter.Rate = 0f;
			emitter.Duration = 0.05f;
			effect.MaxParticles = count;
		}

		life = Math.Max( life, layer.SpawnDelay + emitting + lifetime );

		var sprite = go.AddComponent<ParticleSpriteRenderer>();
		sprite.Additive = layer.Additive;
		sprite.Shadows = false;
		sprite.Lighting = !layer.Additive;
		sprite.Scale = 1f;
		sprite.DepthFeather = overlay ? 0f : 4f;

		// The sheet holds a number of looks to pick from, each followed by its frames of animation.
		int variant = Random.Shared.Next( layer.Variants );
		int first = Math.Min( layer.FirstTile + variant * ( layer.Frames > 1 ? layer.Frames : 1 ), tiles.Length - 1 );
		int frames = Math.Min( layer.Frames, tiles.Length - first );
		if ( frames > 1 )
			sprite.Sprite = Sprite.FromTextures( tiles.Skip( first ).Take( frames ), layer.FrameRate > 0f ? layer.FrameRate : frames / lifetime );
		else
			sprite.Texture = tiles[first];

		if ( overlay )
		{
			sprite.RenderOptions.Game = false;
			sprite.RenderOptions.Overlay = true;
		}
	}

	static ParticleFloat Shape( Varying value, float scale )
	{
		if ( value.Life is { Length: > 1 } )
		{
			float peak = Math.Max( 0.0001f, value.Life.Max( x => x.Value ) );
			var curve = new Curve( value.Life.Select( x => new Curve.Frame( Math.Clamp( x.Time, 0f, 1f ), x.Value / peak ) ).ToArray() );
			curve.ValueRange = new Vector2( 0f, peak * value.Base * scale );
			return new ParticleFloat { Type = ParticleFloat.ValueType.Curve, Evaluation = ParticleFloat.EvaluationType.Life, CurveA = curve };
		}

		if ( value.Random > 0f ) return new ParticleFloat( value.Low * scale, value.Base * scale );
		return value.Base * scale;
	}

	static ParticleGradient Tint( EffectLayer layer )
	{
		if ( layer.TintLife is not { Length: > 1 } ) return layer.Tint;

		var gradient = new Gradient( layer.TintLife.Select( x => new Gradient.ColorFrame( Math.Clamp( x.Time, 0f, 1f ), x.Value * layer.Tint ) ).ToArray() );
		return new ParticleGradient { Type = ParticleGradient.ValueType.Gradient, Evaluation = ParticleGradient.EvaluationType.Life, GradientA = gradient };
	}
}
