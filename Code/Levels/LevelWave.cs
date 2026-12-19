using System;
using Sandbox;

namespace CrysisMount.Levels;

/// <summary>
/// A wave the level rolls in to the shore, as the game does: the strip rises out of the sea, runs toward the land at its
/// speed and fades as it breaks, then starts again a little further out or in, each time a little different.
/// </summary>
[Title( "Level Wave" ), Category( "Crysis Mount" ), Icon( "waves" )]
public sealed class LevelWave : Component
{
	/// <summary>Toward the shore, flat, in this object's space.</summary>
	[Property] public Vector3 Shoreward { get; set; } = Vector3.Forward;

	/// <summary>Inches a second, with its spread.</summary>
	[Property] public float Speed { get; set; } = 200f;
	[Property] public float SpeedSpread { get; set; }

	/// <summary>Seconds a wave lives, with its spread.</summary>
	[Property] public float Life { get; set; } = 8f;
	[Property] public float LifeSpread { get; set; }

	/// <summary>How far, in inches, where it starts may wander.</summary>
	[Property] public float Wander { get; set; }

	/// <summary>How high it rises, as a share of the strip's own crest, with its spread.</summary>
	[Property] public float Height { get; set; } = 1f;
	[Property] public float HeightSpread { get; set; }

	[Property] public float Opacity { get; set; } = 0.55f;

	ModelRenderer _drawn;
	Vector3 _home;
	float _age, _life, _speed, _height, _start;

	protected override void OnStart()
	{
		_home = LocalPosition;
		_drawn = Components.Get<ModelRenderer>();
		_age = Random.Shared.Float( 0f, Life );
		Begin();
	}

	void Begin()
	{
		_life = MathF.Max( Life + Random.Shared.Float( -LifeSpread, LifeSpread ), 1f );
		_speed = MathF.Max( Speed + Random.Shared.Float( -SpeedSpread, SpeedSpread ), 0f );
		_height = MathF.Max( Height + Random.Shared.Float( -HeightSpread, HeightSpread ), 0.1f );
		_start = Random.Shared.Float( -Wander, Wander ) - _speed * _life * 0.5f;
	}

	protected override void OnUpdate()
	{
		if ( !_drawn.IsValid() ) return;
		_age += Time.Delta;
		if ( _age >= _life )
		{
			_age -= _life;
			Begin();
		}

		float share = _age / _life;
		// It swells as it comes in, then flattens and fades as it breaks on the shore.
		float swell = MathF.Sin( share * MathF.PI );
		LocalPosition = _home + Shoreward * ( _start + _speed * _age );
		LocalScale = new Vector3( 1f, 1f, MathF.Max( swell * _height, 0.01f ) );
		_drawn.Tint = Color.White.WithAlpha( Opacity * MathF.Pow( swell, 0.6f ) );
	}
}
