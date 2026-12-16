using System;
using Sandbox;
using Sandbox.Rendering;

namespace CrysisMount.Suit;

public sealed partial class ExoSuit
{
	static readonly Color GuardColor = new( 0.35f, 0.85f, 0.78f );
	static readonly Color DashColor = new( 1f, 0.72f, 0.25f );
	static readonly Color ForceColor = new( 0.95f, 0.38f, 0.45f );
	static readonly Color VeilColor = new( 0.62f, 0.55f, 1f );

	static Color ColorOf( SuitMode mode ) => mode switch
	{
		SuitMode.Guard => GuardColor,
		SuitMode.Dash => DashColor,
		SuitMode.Force => ForceColor,
		_ => VeilColor,
	};

	static string NameOf( SuitMode mode ) => mode switch
	{
		SuitMode.Guard => "GUARD",
		SuitMode.Dash => "DASH",
		SuitMode.Force => "FORCE",
		_ => "VEIL",
	};

	float _shownEnergy = MaxEnergy;

	/// <summary>
	/// The suit's readout: a ladder of energy cells up the left edge of the screen with the four modes
	/// beside it, and a wash of the mode's colour over the view when something happens.
	/// </summary>
	void DrawDisplay()
	{
		var camera = Scene.Camera;
		if ( !camera.IsValid() ) return;

		var hud = camera.Hud;
		float scale = Screen.Height / 1080f;
		var color = ColorOf( Mode );

		_shownEnergy = _shownEnergy.LerpTo( Energy, Math.Min( 1f, Time.Delta * 10f ) );

		// Colour wash: on a mode change, on an absorbed hit, and faintly for as long as the veil is up.
		float wash = Math.Max( 0f, 1f - _sinceSwitch / 0.45f ) * 0.16f;
		wash = Math.Max( wash, Math.Max( 0f, 1f - _sinceHit / 0.3f ) * 0.22f );
		if ( IsVeiled ) wash = Math.Max( wash, 0.06f + MathF.Sin( Time.Now * 2.2f ) * 0.015f );
		if ( wash > 0.001f )
			Box( hud, new Rect( 0, 0, Screen.Width, Screen.Height ), color.WithAlpha( wash ) );

		const int Cells = 16;
		float cellWidth = 34f * scale, cellHeight = 9f * scale, gap = 4f * scale;
		float left = 46f * scale;
		float ladderHeight = Cells * (cellHeight + gap) - gap;
		float bottom = Screen.Height * 0.5f + ladderHeight * 0.5f;

		bool low = Energy < 20f;
		float blink = low ? 0.55f + MathF.Sin( Time.Now * 12f ) * 0.45f : 1f;
		float filled = _shownEnergy / MaxEnergy * Cells;

		for ( int i = 0; i < Cells; i++ )
		{
			float y = bottom - (i + 1) * (cellHeight + gap) + gap;
			// Cells narrow towards the top, so the ladder leans like a blade.
			float width = cellWidth * (1f - i * 0.022f);
			float level = Math.Clamp( filled - i, 0f, 1f );

			Box( hud, new Rect( left, y, width, cellHeight ), Color.Black.WithAlpha( 0.35f ) );
			if ( level > 0f )
				Box( hud, new Rect( left, y, width * level, cellHeight ), color.WithAlpha( (0.55f + 0.45f * level) * blink ) );
		}

		// Spine along the ladder.
		Box( hud, new Rect( left - 8f * scale, bottom - ladderHeight, 3f * scale, ladderHeight ), color.WithAlpha( 0.8f ) );

		hud.DrawText( $"{MathF.Round( _shownEnergy )}", 30f * scale, Color.White.WithAlpha( 0.95f * blink ), new Vector2( left - 8f * scale, bottom + 12f * scale ), TextFlag.LeftTop );
		hud.DrawText( "EXO", 13f * scale, color.WithAlpha( 0.9f ), new Vector2( left - 8f * scale, bottom - ladderHeight - 24f * scale ), TextFlag.LeftTop );

		// The four modes, stacked beside the ladder; the active one is drawn solid and named.
		float tile = 16f * scale;
		float modesLeft = left + cellWidth + 16f * scale;
		for ( int i = 0; i < 4; i++ )
		{
			var mode = (SuitMode)i;
			bool active = mode == Mode;
			float y = bottom - ladderHeight + i * (tile + 10f * scale);
			var modeColor = ColorOf( mode );

			Box( hud, new Rect( modesLeft, y, active ? tile * 1.6f : tile, tile ), modeColor.WithAlpha( active ? 0.95f : 0.28f ) );
			hud.DrawText( NameOf( mode ), (active ? 15f : 12f) * scale, (active ? Color.White : modeColor).WithAlpha( active ? 1f : 0.55f ),
				new Vector2( modesLeft + tile * 1.6f + 8f * scale, y + tile * 0.5f ), TextFlag.LeftCenter );
		}

		hud.DrawText( "H", 12f * scale, Color.White.WithAlpha( 0.45f ), new Vector2( modesLeft, bottom - ladderHeight + 4f * (tile + 10f * scale) ), TextFlag.LeftTop );
	}

	static void Box( HudPainter hud, Rect rect, Color color )
	{
		var none = Vector4.Zero;
		var clear = Color.Transparent;
		hud.DrawRect( rect, color, none, none, clear );
	}
}
