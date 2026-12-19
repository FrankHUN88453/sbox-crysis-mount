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
/// <summary>
/// The game's particle turbulence, which this engine's particles don't have: each particle wanders at random in every
/// direction (Turbulence3DSpeed) and circles about the up axis (TurbulenceSize and TurbulenceSpeed), as a butterfly
/// flutters about instead of flying off in a line.
/// </summary>
public sealed class EffectTurbulence : Component
{
	/// <summary>How hard each particle is pushed about, in inches a second each second.</summary>
	public float Wander;
	/// <summary>The circle's radius in inches and its speed in degrees a second.</summary>
	public float SwirlSize, SwirlSpeed;
	/// <summary>The fastest a particle may go while wandering, in inches a second; zero for no limit.</summary>
	public float Fastest;
	/// <summary>The share of its speed a particle loses each second to the air (the game's AirResistance).</summary>
	public float Drag;

	static float Seed( Particle p )
	{
		float x = MathF.Sin( p.StartPosition.x * 12.9898f + p.StartPosition.y * 78.233f + p.StartPosition.z * 37.719f + p.BornTime * 4.1f ) * 43758.547f;
		return x - MathF.Floor( x );
	}

	ParticleEffect _effect;

	protected override void OnEnabled()
	{
		_effect = Components.Get<ParticleEffect>();
		if ( _effect.IsValid() ) _effect.OnPreStep += Step;
	}

	protected override void OnDisabled()
	{
		if ( _effect.IsValid() ) _effect.OnPreStep -= Step;
		_effect = null;
	}

	void Step( float delta )
	{
		if ( !_effect.IsValid() || delta <= 0f ) return;
		float now = Time.Now;
		float turn = SwirlSpeed * MathF.PI / 180f;
		float slowed = Drag > 0f ? MathF.Exp( -Drag * delta ) : 1f;
		foreach ( var p in _effect.Particles )
		{
			if ( Drag > 0f ) p.Velocity *= slowed;

			if ( Wander > 0f )
			{
				// Smooth noise of its own for each particle, changing about once a second. Its seed comes from where and
				// when it was born: the engine's own random numbers aren't filled in for every emitter.
				float seed = Seed( p ) * 977f;
				var push = new Vector3(
					Sandbox.Utility.Noise.Perlin( seed, now * 1.3f, 11f ) - 0.5f,
					Sandbox.Utility.Noise.Perlin( seed, now * 1.3f, 37f ) - 0.5f,
					Sandbox.Utility.Noise.Perlin( seed, now * 1.3f, 71f ) - 0.5f ) * 4f;
				p.Velocity += push * Wander * delta;
				// No faster than the game lets it fly: its air resistance holds it to about its starting speed.
				if ( Fastest > 0f && p.Velocity.Length > Fastest ) p.Velocity = p.Velocity.Normal * Fastest;
			}

			if ( SwirlSize > 0f && turn != 0f )
			{
				float phase = p.Age * turn + Seed( p ) * 7.3f * MathF.Tau;
				float before = phase - turn * delta;
				p.Position += new Vector3( MathF.Cos( phase ) - MathF.Cos( before ), MathF.Sin( phase ) - MathF.Sin( before ), 0f ) * SwirlSize;
			}
		}
	}
}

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

	/// <summary>Whether the effect being built keeps going for as long as it stands, as the level's own effects do.</summary>
	static bool Forever;
	/// <summary>The layer being made is a stream too slow for the engine's emitter, let out in bursts instead.</summary>
	static bool Slow;

	/// <summary>
	/// Play an effect by the name the game's scripts use for it. Returns the object holding it, or null
	/// when the effect isn't there or has nothing this can draw.
	/// </summary>
	public static GameObject Play( string name, Vector3 position, Rotation rotation, GameObject follow = null, bool overlay = false, float longest = 4f, float scale = 1f, float sustain = 1.5f, bool forever = false )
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
		Forever = forever;
		try
		{
			Build( mount, effect, root, overlay, scale, longest, ref life );
		}
		finally
		{
			Forever = false;
		}

		if ( root.Children.Count == 0 )
		{
			root.Destroy();
			return null;
		}

		if ( !forever ) root.AddComponent<EffectExpiry>().After = Math.Min( longest, life ) + 0.1f;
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

		// Made switched off and switched on once set up: a particle emitter put on a live object starts at once with its
		// own defaults (a burst of a hundred, then on and on), before any of the game's numbers reach it, and an effect
		// meant to go off once went on pouring as if played again and again.
		var go = new GameObject( parent, false, layer.Name ?? "layer" );
		var effect = go.AddComponent<ParticleEffect>();
		effect.Lifetime = new ParticleFloat( shortest, lifetime );
		effect.Space = layer.Relative ? ParticleEffect.SimulationSpace.Local : ParticleEffect.SimulationSpace.World;
		effect.ApplyColor = true;
		effect.ApplyAlpha = true;
		effect.ApplyShape = true;
		effect.ApplyRotation = true;
		effect.Scale = Shape( layer.Size, ( model is null ? Metre : 1f ) * scale );

		// Smoke is lit and softened by the game's own shaders; drawn plainly it has to be thinner to read the same.
		// (Only big soft puffs: drops, sparks and the like, a hand's width or less, keep the game's own strength.)
		effect.Alpha = Shape( layer.Alpha, layer.Additive || model is not null || layer.Size.Base < 0.3f ? 1f : 0.3f );
		effect.Gradient = Tint( layer );
		effect.StartVelocity = new ParticleFloat( layer.Speed.Low * Metre * scale, layer.Speed.Base * Metre * scale );
		// The game's air resistance takes a share of the speed each second; this engine's damping takes off a fixed
		// amount instead, and stopped a butterfly dead in a fraction of a second. It is done by EffectTurbulence below.
		effect.Damping = 0f;
		if ( layer.RandomAngle > 0f ) effect.Roll = new ParticleFloat( 0f, layer.RandomAngle );
		if ( layer.Stretch > 0f ) effect.Stretch = 1f + layer.Stretch;

		if ( layer.Gravity != 0f )
		{
			effect.Force = true;
			effect.ForceSpace = ParticleEffect.SimulationSpace.World;
			effect.ForceDirection = Vector3.Down * 9.81f * Metre * layer.Gravity;
			effect.ForceScale = 1f;
		}

		// Started anywhere in a box round the emitter where the game scatters them; otherwise from its point, in a cone.
		ParticleEmitter emitter;
		if ( layer.Scatter.LengthSquared > 0.0001f )
		{
			var box = go.AddComponent<ParticleBoxEmitter>();
			// The game's emitter points along its y axis, which is this one's forward (x); across are its x and z.
			box.Size = new Vector3( layer.Scatter.y, layer.Scatter.x, layer.Scatter.z ) * 2f * Metre * scale;
			go.LocalPosition += Vector3.Forward * layer.Raise * Metre * scale;
			emitter = box;
		}
		else
		{
			var cone = go.AddComponent<ParticleConeEmitter>();
			cone.ConeAngle = Math.Clamp( layer.EmitAngle, 1f, 180f );
			cone.ConeNear = 0f;
			cone.ConeFar = Math.Max( 0.5f, layer.Offset * Metre * scale );
			emitter = cone;
		}
		emitter.Loop = false;
		emitter.DestroyOnEnd = false;
		emitter.Delay = layer.SpawnDelay;

		float emitting = 0f;
		if ( layer.Continuous )
		{
			emitting = Math.Min( layer.EmitterLife > 0f ? layer.EmitterLife : Sustain, longest );
			emitter.Rate = Math.Min( count / lifetime, 60f );
			// Joined into one ribbon, the drops must come close enough for their trails to meet.
			if ( layer.Connected ) emitter.Rate = Math.Clamp( count / lifetime, 30f, 60f );
			emitter.Burst = 0f;
			emitter.Duration = emitting;
			effect.MaxParticles = Math.Clamp( (int)( emitter.Rate.ConstantValue * lifetime ) + 2, 2, 96 );

			// This engine's emitter lets out nothing at all at under one a second (five butterflies over their twenty
			// seconds): such a slow stream comes out at once instead, each living a different while, so they don't
			// all go together.
			if ( emitter.Rate.ConstantValue < 1f )
			{
				emitter.Rate = 0f;
				emitter.Burst = count;
				effect.MaxParticles = count;
				effect.Lifetime = new ParticleFloat( lifetime * 0.5f, lifetime );
				Slow = true;
			}
		}
		else
		{
			emitter.Burst = count;
			emitter.Rate = 0f;
			emitter.Duration = 0.05f;
			effect.MaxParticles = count;
		}

		life = Math.Max( life, layer.SpawnDelay + emitting + lifetime );

		// A level's effect starts over each time it ends: a stream keeps pouring, a burst comes again.
		if ( Forever )
		{
			emitter.Loop = true;
			// A slow stream (five butterflies over their twenty seconds) needs a window as long as a particle lives, or
			// none comes out in it at all.
			emitter.Duration = layer.Continuous && !Slow
				? ( layer.EmitterLife > 0f ? layer.EmitterLife : Math.Max( 2f, lifetime ) )
				: Math.Max( lifetime, 0.5f );
		}
		Slow = false;

		var sprite = go.AddComponent<ParticleSpriteRenderer>();
		sprite.Additive = layer.Additive;
		sprite.Shadows = false;
		sprite.Lighting = !layer.Additive;
		sprite.Scale = 1f;
		sprite.DepthFeather = overlay ? 0f : 4f;

		// A trail behind each particle, as long as the game's tail says, in seconds of its flight: a pouring stream
		// reads as a stream of falling drops, a spark as its streak. Joined particles trail at least to the one before.
		float tail = layer.Tail;
		if ( layer.Connected && emitter.Rate.ConstantValue > 0f ) tail = MathF.Max( tail, 2f / emitter.Rate.ConstantValue );
		if ( tail > 0f )
		{
			sprite.VelocityStretch = true;
			sprite.StretchTime = Math.Clamp( tail, 0.01f, 2f );
		}

		// The sheet holds a number of looks to pick from, each followed by its frames of animation.
		int variant = Random.Shared.Next( layer.Variants );
		int first = Math.Min( layer.FirstTile + variant * ( layer.Frames > 1 ? layer.Frames : 1 ), tiles.Length - 1 );
		int frames = Math.Min( layer.Frames, tiles.Length - first );
		if ( frames > 1 )
			sprite.Sprite = Sprite.FromTextures( tiles.Skip( first ).Take( frames ), layer.FrameRate > 0f ? layer.FrameRate : frames / lifetime );
		else
			sprite.Sprite = Sprite.FromTexture( tiles[first] );

		if ( overlay )
		{
			sprite.RenderOptions.Game = false;
			sprite.RenderOptions.Overlay = true;
		}

		// Butterflies and the like wander and circle as they fly, and keep out of the ground; and anything the air
		// slows is slowed here.
		bool swirls = layer.SwirlSize > 0f && layer.SwirlSpeed != 0f;
		if ( layer.Wander > 0f || swirls || layer.Drag > 0f )
		{
			var flutter = go.AddComponent<EffectTurbulence>();
			flutter.Wander = layer.Wander * Metre * scale;
			flutter.SwirlSize = swirls ? layer.SwirlSize * Metre * scale : 0f;
			flutter.SwirlSpeed = layer.SwirlSpeed;
			flutter.Drag = layer.Drag;
			// Only where nothing slows it does a wandering particle need holding to about the game's speed.
			flutter.Fastest = layer.Drag > 0f ? 0f : MathF.Max( layer.Speed.Base, 1f ) * 1.5f * Metre * scale;
		}

		if ( layer.FacesFlight ) sprite.FaceVelocity = true;

		// Glow-worms light the leaves about them.
		if ( layer.LightRadius > 0f && layer.LightStrength > 0f && !overlay )
		{
			var lights = go.AddComponent<ParticleLightRenderer>();
			lights.MaximumLights = Math.Min( count, 16 );
			lights.Ratio = 1f;
			lights.CastShadows = false;
			lights.UseParticleColor = true;
			lights.Scale = layer.LightRadius * Metre * scale;
			lights.Brightness = layer.LightStrength;
		}

		// Only what flies or crawls about freely is kept out of the ground: drops poured from a hole start against the
		// container's own shell, and would stop dead on it.
		if ( layer.Collides && ( layer.Wander > 0f || swirls ) && count <= 32 )
		{
			effect.Collision = true;
			effect.CollisionRadius = MathF.Max( 1f, layer.Size.Base * Metre * scale * 0.25f );
			effect.Bounce = 0.3f;
		}

		go.Enabled = true;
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
