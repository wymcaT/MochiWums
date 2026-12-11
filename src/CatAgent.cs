using System;
using System.Collections.Generic;
using System.Drawing;

namespace MochiCatPet
{
    public enum PetAiState
    {
        Idle = 0,
        PreJump = 1,
        Hopping = 2,
        Waddling = 3,
        Melting = 4,
        Sleeping = 5,
        Stretching = 6,   // 伸懒腰
        EarWiggle = 7,    // 抖耳朵/果冻摇晃
        LookAround = 8,   // 左右歪头卖萌
        Somersault = 9,   // 开心翻跟头
        Dance = 10,       // 开心摇摆舞
        Sneeze = 11,      // 打个小喷嚏
        SocialApproach = 12, // 跑去找另一只 wum
        SocialNuzzle = 13,   // 和另一只 wum 贴贴蹭蹭
        SocialStackJump = 14 // 蓄力跳到另一只 wum 头顶叠罗汉
    }

    public sealed class CatAgent : IDisposable
    {
        public SoftBodyMesh Mesh { get; private set; }
        public readonly JellyRenderer Renderer;
        public readonly CatWindow Window;
        public readonly ParticleSystem Particles;

        public SkinEntry CurrentSkin { get; private set; }
        public SizePreset IndividualSize { get; private set; }
        public int IndividualSoftnessPercent { get; private set; }

        public PetAiState AiState { get { return _aiState; } }
        public bool IsBeingPetted { get { return _isBeingPetted; } }
        public bool IsDissolving { get { return _isDissolving; } }
        public bool IsDissolveFinished { get { return _isDissolveFinished; } }
        public float StackCarryTimer;
        public float StackRideTimer;
        public float SocialCooldown;

        private CatTextureSet _textures;
        private readonly PetSettings _settings;
        private readonly SoundSynth _sound;
        private readonly Random _rng;
        private readonly Action<CatAgent, int, int> _onRightClick;

        // AI state
        private PetAiState _aiState = PetAiState.Idle;
        private float _aiTimer = 2.0f;
        private float _stateElapsed = 0f;
        private float _idleSinceInteract = 0f;
        private int _comboHopsLeft = 0;
        private int _hopDir = 1;
        private float _hopPower = 1.0f;
        private float _waddleStepTimer = 0f;
        private int _waddleStepsLeft = 0;
        private float _sleepZTimer = 0f;
        private float _subActionTimer = 0f;
        private int _subActionStep = 0;

        // Social interaction with other wums
        private CatAgent _socialTarget;
        private bool _socialWantStack;
        private bool _nuzzleFacingLeft;
        private float _socialHeartCooldown;
        private float _collisionReactCooldown;

        // Expression & Mood state
        private float _blinkTimer = 3.2f;
        private float _blinkRemain = 0f;
        private float _happyTimer = 0f;
        private float _surprisedTimer = 0f;
        private float _dizzyTimer = 0f;
        private float _blushAmount = 0f;
        private bool _isBeingPetted = false;

        // Lively horizontal flip / turn animation state
        private bool _desiredFacingLeft;
        private float _turnAnimTime = -1f;
        private bool _turnSwapped;
        private float _turnCooldown;

        // Pointer drag & high-response throw history tracking
        private bool _pointerDown;
        private float _downX, _downY;
        private double _downTime;
        private bool _hasDragged;
        private readonly float[] _histX = new float[16];
        private readonly float[] _histY = new float[16];
        private readonly double[] _histT = new double[16];
        private int _histCount;
        private int _histHead;

        // Shake detection while grabbed
        private float _prevDragDx;
        private float _shakeEnergy;
        private float _shakeSweatCooldown;

        // Hover petting & in-place jiggle tracking
        private bool _hasPrevCursor;
        private float _prevCurX, _prevCurY;
        private float _petAccum;
        private float _petHeartCooldown;
        private float _petPurrCooldown;
        private float _hoverRippleCooldown;
        private double _lastTimeSec;

        // Powder dissolve exit animation state
        private bool _isDissolving;
        private bool _isDissolveFinished;
        private float _dissolveTime;
        private float _dissolveProgress;
        private float _dissolveWindDir = 1.0f;
        private int _dissolveWinX;
        private int _dissolveWinY;
        private CatExpression _dissolveExpr = CatExpression.Happy;

        public CatAgent(
            SkinEntry skin,
            CatTextureSet textures,
            PetSettings settings,
            SoundSynth sound,
            Random rng,
            SizePreset sizePreset,
            int softnessPercent,
            float dpiScale,
            float startX,
            float startBottomY,
            Action<CatAgent, int, int> onRightClick)
        {
            CurrentSkin = skin;
            _textures = textures;
            _settings = settings;
            _sound = sound;
            _rng = rng;
            _onRightClick = onRightClick;
            IndividualSize = sizePreset;
            IndividualSoftnessPercent = PetSettings.ClampSoftness(softnessPercent);

            float petWidth = PetSettings.GetPixelSizeForPreset(sizePreset, dpiScale);
            Particles = new ParticleSystem(rng);
            Mesh = new SoftBodyMesh(textures.Expressions[0], petWidth, startX, startBottomY);
            Mesh.ApplySoftnessPercent(IndividualSoftnessPercent);

            int canvasSize = ComputeCanvasSize(petWidth, textures.AspectRatio);
            Renderer = new JellyRenderer(canvasSize);
            Window = new CatWindow(canvasSize);
            Window.ClickThrough = settings.ClickThrough;

            Window.HitTestHandler = delegate(int sx, int sy)
            {
                float u, v;
                return Mesh.HitTestScreenPoint(sx, sy, 6f, out u, out v);
            };
            Window.PointerDownHandler = OnPointerDown;
            Window.PointerMoveHandler = OnPointerMove;
            Window.PointerUpHandler = OnPointerUp;
            Window.DoubleClickHandler = OnDoubleClick;
            Window.RightClickHandler = delegate(int sx, int sy)
            {
                if (_onRightClick != null) _onRightClick(this, sx, sy);
            };
            Window.CaptureLostHandler = delegate()
            {
                if (_pointerDown)
                {
                    _pointerDown = false;
                    Mesh.EndGrab(0f, 0f);
                }
            };

            Window.Show();
            Window.SetAlwaysOnTop(settings.AlwaysOnTop);
            _aiTimer = 1.6f + (float)_rng.NextDouble() * 1.8f;
        }

        private static int ComputeCanvasSize(float petWidth, float aspectRatio)
        {
            float maxDim = Math.Max(petWidth, petWidth * Math.Max(0.6f, aspectRatio));
            int sz = (int)(maxDim * 3.15f);
            if (sz < 420) sz = 420;
            if (sz > 800) sz = 800;
            return ((sz + 15) / 16) * 16;
        }

        public void SetSkin(SkinEntry skin, CatTextureSet textures, float dpiScale, double nowSec)
        {
            if (skin == null || textures == null || _isDissolving) return;
            float cx = Mesh.ComX;
            float bottomY = Mesh.MaxY;
            float vx = Mesh.ComVx;
            float vy = Mesh.ComVy;
            bool wasFacingLeft = Mesh.IsFacingLeft;

            CurrentSkin = skin;
            _textures = textures;

            float petW = PetSettings.GetPixelSizeForPreset(IndividualSize, dpiScale);
            SoftBodyMesh newMesh = new SoftBodyMesh(textures.Expressions[0], petW, cx, bottomY);
            newMesh.ApplySoftnessPercent(IndividualSoftnessPercent);
            if (wasFacingLeft) newMesh.SetFacingLeft(true);
            newMesh.ApplyWholeBodyImpulse(vx * 0.5f, vy * 0.5f, 0f);
            newMesh.ApplySquishWave(175f * (petW / 160f));
            Mesh = newMesh;

            Renderer.ResizeIfNeeded(ComputeCanvasSize(petW, textures.AspectRatio));
            Particles.SpawnSparkle(cx, Mesh.ComY, petW / 160f, 5);
            _happyTimer = Math.Max(_happyTimer, 0.9f);
            _sound.Play(CatSoundKind.Boop, _settings.SoundEnabled, nowSec);
        }

        public void SetIndividualSize(SizePreset preset, float dpiScale)
        {
            IndividualSize = preset;
            float targetWidth = PetSettings.GetPixelSizeForPreset(preset, dpiScale);
            if (Math.Abs(Mesh.PetWidth - targetWidth) > 1.5f)
            {
                Mesh.SetSize(targetWidth, true);
                Renderer.ResizeIfNeeded(ComputeCanvasSize(targetWidth, _textures.AspectRatio));
                Mesh.ApplySquishWave(145f * (targetWidth / 160f));
            }
        }

        public void SetIndividualSoftnessPercent(int percent, bool wiggle)
        {
            IndividualSoftnessPercent = PetSettings.ClampSoftness(percent);
            Mesh.ApplySoftnessPercent(IndividualSoftnessPercent);
            if (wiggle)
            {
                Mesh.ApplySquishWave(155f * (Mesh.PetWidth / 160f));
            }
        }

        public void RequestFacingLeft(bool facingLeft, bool forceImmediate)
        {
            if (_isDissolving || Mesh.IsGrabbed) return;
            if (facingLeft == _desiredFacingLeft && _turnAnimTime < 0f && Mesh.IsFacingLeft == facingLeft) return;
            if (!forceImmediate && _turnCooldown > 0f) return;

            _desiredFacingLeft = facingLeft;
            _turnAnimTime = 0f;
            _turnSwapped = false;
            _turnCooldown = 0.40f;
        }

        private void UpdateTurnAnimation(float dt)
        {
            if (_turnCooldown > 0f) _turnCooldown = Math.Max(0f, _turnCooldown - dt);

            if (_turnAnimTime < 0f)
            {
                Mesh.TurnSquashX = 1.0f;
                return;
            }

            const float halfDur = 0.08f;
            const float totalDur = 0.16f;
            _turnAnimTime += dt;

            if (_turnAnimTime < halfDur)
            {
                float p = _turnAnimTime / halfDur;
                // Smooth squeeze inward to 0.34x width
                Mesh.TurnSquashX = 1.0f - 0.66f * (p * p);
            }
            else if (_turnAnimTime < totalDur)
            {
                if (!_turnSwapped)
                {
                    _turnSwapped = true;
                    Mesh.SetFacingLeft(_desiredFacingLeft);
                }
                float p = (_turnAnimTime - halfDur) / halfDur;
                // Pop cheerfully back out with tiny playful overshoot (0.34 -> 1.06 -> 1.0)
                float ease = 1f - (1f - p) * (1f - p);
                Mesh.TurnSquashX = 0.34f + 0.66f * ease + (float)Math.Sin(p * Math.PI) * 0.06f;
            }
            else
            {
                if (!_turnSwapped)
                {
                    _turnSwapped = true;
                    Mesh.SetFacingLeft(_desiredFacingLeft);
                }
                Mesh.TurnSquashX = 1.0f;
                _turnAnimTime = -1f;
            }
        }

        public void ApplyGlobalWindowFlags()
        {
            Window.ClickThrough = _settings.ClickThrough;
            Window.SetAlwaysOnTop(_settings.AlwaysOnTop);
        }

        public void StartDissolve(double nowSec)
        {
            if (_isDissolving) return;
            _isDissolving = true;
            _isDissolveFinished = false;
            _dissolveTime = 0f;
            _dissolveProgress = 0f;
            _dissolveWindDir = (_rng.Next(2) == 0) ? 1.0f : -1.0f;
            _dissolveExpr = (_rng.Next(2) == 0) ? CatExpression.Happy : CatExpression.Sleep;

            if (_pointerDown)
            {
                _pointerDown = false;
                Window.EndPointerCapture();
                Mesh.EndGrab(0f, 0f);
            }
            Window.SuspendHitTest = true;

            // Ensure generous canvas margin for drifting powder cloud and lock window anchor smoothly
            int dissolveCanvas = Math.Max(Renderer.CanvasSize, (int)(Mesh.PetWidth * 3.8f));
            Renderer.ResizeIfNeeded(dissolveCanvas);
            int half = Renderer.CanvasSize / 2;
            float bboxCx = 0.5f * (Mesh.MinX + Mesh.MaxX);
            float bboxCy = 0.5f * (Mesh.MinY + Mesh.MaxY);
            // Offset anchor slightly into wind & upward so drifting powder never clips canvas edges!
            _dissolveWinX = (int)Math.Round(bboxCx + _dissolveWindDir * Mesh.PetWidth * 0.45f - half);
            _dissolveWinY = (int)Math.Round(bboxCy - Mesh.PetHeight * 0.35f - half);

            _sound.Play(CatSoundKind.Dissolve, _settings.SoundEnabled, nowSec);
        }

        private void EmitDissolveBandGrains(PremulTexture tex, float prevProg, float currProg)
        {
            float scale = Mesh.PetWidth / 160f;
            int tw = tex.Width;
            int th = tex.Height;
            // Sample a fine grid of UVs across the cat and emit real-colored grains right as each pixel crosses the dissolve front!
            const int cols = 42;
            const int rows = 38;
            for (int r = 0; r < rows; r++)
            {
                float v = (r + 0.5f) / rows;
                int ty = Math.Min(th - 1, (int)(v * th));
                int rowOff = ty * tw;
                for (int c = 0; c < cols; c++)
                {
                    float u = (c + 0.5f) / cols;
                    float thVal = JellyRenderer.EvaluateDissolveThreshold(u, v);
                    if (thVal >= prevProg && thVal < currProg)
                    {
                        int tx = Math.Min(tw - 1, (int)(u * tw));
                        byte a = tex.Alpha[rowOff + tx];
                        if (a < 80) continue;

                        uint premul = tex.Pixels[rowOff + tx];
                        byte pr = (byte)((premul >> 16) & 0xFFu);
                        byte pg = (byte)((premul >> 8) & 0xFFu);
                        byte pb = (byte)(premul & 0xFFu);
                        // Un-premultiply roughly for bright crisp grain color
                        byte cr = (a > 0) ? (byte)Math.Min(255, pr * 255 / a) : (byte)255;
                        byte cg = (a > 0) ? (byte)Math.Min(255, pg * 255 / a) : (byte)255;
                        byte cb = (a > 0) ? (byte)Math.Min(255, pb * 255 / a) : (byte)255;

                        float wx, wy;
                        if (Mesh.MapUvToWorld(u, v, out wx, out wy))
                        {
                            Particles.SpawnPowderGrain(wx, wy, scale, cr, cg, cb, _dissolveWindDir);
                            // Occasional tiny pearlescent farewell sparkle along the crumbling edge!
                            if (_rng.Next(26) == 0)
                            {
                                Particles.SpawnSparkle(wx, wy, scale * 0.72f, 1);
                            }
                        }
                    }
                }
            }
        }

        public void TriggerPlayfulBounce(double nowSec)
        {
            WakeUp();
            float scale = Mesh.PetWidth / 160f;
            float dir = (_rng.Next(2) == 0) ? -1f : 1f;
            RequestFacingLeft(dir < 0f, true);
            Mesh.ApplyHopLaunch(dir * (180f + (float)_rng.NextDouble() * 190f) * scale, -(640f + (float)_rng.NextDouble() * 140f) * scale);
            Mesh.ApplySquishWave(180f * scale);
            _happyTimer = 1.4f;
            Particles.SpawnSparkle(Mesh.ComX, Mesh.MinY, scale, 4);
            Particles.SpawnHeart(Mesh.ComX, Mesh.MinY - 12f * scale, scale);
            _sound.Play(CatSoundKind.Hop, _settings.SoundEnabled, nowSec);
        }

        public void TriggerSyncDance(float duration)
        {
            if (Mesh.IsGrabbed || !Mesh.IsGrounded || _isBeingPetted) return;
            if (_aiState != PetAiState.Idle && _aiState != PetAiState.LookAround) return;
            _aiState = PetAiState.Dance;
            _aiTimer = duration;
            _stateElapsed = 0f;
            _subActionTimer = 0f;
            _subActionStep = 0;
            _happyTimer = Math.Max(_happyTimer, duration);
        }

        public void TriggerStartNuzzle(CatAgent partner, float duration, bool faceLeft)
        {
            if (Mesh.IsGrabbed || _isBeingPetted) return;
            _socialTarget = partner;
            _nuzzleFacingLeft = faceLeft;
            _aiState = PetAiState.SocialNuzzle;
            _aiTimer = duration;
            _stateElapsed = 0f;
            _socialHeartCooldown = 0.25f;
            _happyTimer = Math.Max(_happyTimer, duration);
            SocialCooldown = 7.0f;
            RequestFacingLeft(faceLeft, true);
        }

        public void NotifyWumCollision(CatAgent other, SoftBodyMesh.CatCollisionResult col, double nowSec)
        {
            float scale = Mesh.PetWidth / 160f;
            if (col.TopCatIndex != 0)
            {
                // Stacking contact!
                bool iAmTop = (col.TopCatIndex == 1);
                if (iAmTop)
                {
                    StackRideTimer += 1f / 60f;
                    _happyTimer = Math.Max(_happyTimer, 0.35f);
                    if (_aiState == PetAiState.SocialStackJump || _aiState == PetAiState.Hopping)
                    {
                        _aiState = PetAiState.Idle;
                        _aiTimer = 2.4f;
                        Particles.SpawnSparkle(col.ContactX, col.ContactY, scale, 3);
                        Particles.SpawnHeart(Mesh.ComX, Mesh.MinY - 8f * scale, scale);
                        _sound.Play(CatSoundKind.Boop, _settings.SoundEnabled, nowSec);
                    }
                }
                else
                {
                    StackCarryTimer += 1f / 60f;
                    // Bottom wum playfully launches top wum into the air after carrying for ~3.2s!
                    if (StackCarryTimer > 3.2f && !Mesh.IsGrabbed)
                    {
                        StackCarryTimer = 0f;
                        other.StackRideTimer = 0f;
                        float launchDir = (_rng.Next(2) == 0) ? -1f : 1f;
                        other.Mesh.ApplyHopLaunch(launchDir * 240f * scale, -580f * scale);
                        Mesh.ApplySquishWave(190f * scale);
                        Particles.SpawnSparkle(col.ContactX, col.ContactY, scale, 4);
                        _happyTimer = 1.1f;
                        other._happyTimer = 1.2f;
                        _sound.Play(CatSoundKind.Hop, _settings.SoundEnabled, nowSec);
                        SocialCooldown = 6.0f;
                        other.SocialCooldown = 6.0f;
                    }
                }
                return;
            }

            // Energetic side / bowling collision between two wums!
            if (col.ImpactSpeed > 260f * scale && _collisionReactCooldown <= 0f)
            {
                _collisionReactCooldown = 0.35f;
                WakeUp();
                if (col.ImpactSpeed > 650f * scale)
                {
                    _dizzyTimer = Math.Max(_dizzyTimer, 0.75f);
                    Particles.SpawnSparkle(col.ContactX, col.ContactY, scale, 4);
                    Particles.SpawnSweatdrop(Mesh.ComX, Mesh.MinY, scale);
                    _sound.Play(CatSoundKind.Land, _settings.SoundEnabled, nowSec);
                }
                else
                {
                    _surprisedTimer = Math.Max(_surprisedTimer, 0.35f);
                    Particles.SpawnSparkle(col.ContactX, col.ContactY, scale, 2);
                    _sound.Play(CatSoundKind.Boop, _settings.SoundEnabled, nowSec);
                }
            }
        }

        public void ResetToFloor(Rectangle workArea)
        {
            WakeUp();
            float x = workArea.Left + workArea.Width * (0.35f + (float)_rng.NextDouble() * 0.30f);
            Mesh.ResetPosition(x, workArea.Bottom - 2f);
            Mesh.ApplySquishWave(130f * (Mesh.PetWidth / 160f));
        }

        private void WakeUp()
        {
            _idleSinceInteract = 0f;
            _socialTarget = null;
            if (_aiState == PetAiState.Sleeping || _aiState == PetAiState.Melting ||
                _aiState == PetAiState.SocialApproach || _aiState == PetAiState.SocialNuzzle ||
                _aiState == PetAiState.SocialStackJump)
            {
                _aiState = PetAiState.Idle;
                _aiTimer = 2.0f + (float)_rng.NextDouble() * 2.0f;
            }
        }

        private void RecordPointerHistory(float x, float y, double t)
        {
            _histX[_histHead] = x;
            _histY[_histHead] = y;
            _histT[_histHead] = t;
            _histHead = (_histHead + 1) % _histX.Length;
            if (_histCount < _histX.Length) _histCount++;
        }

        private void ComputeThrowVelocity(out float vx, out float vy)
        {
            vx = 0f;
            vy = 0f;
            if (_histCount < 2) return;

            int len = _histX.Length;
            int newest = (_histHead - 1 + len) % len;
            double newestT = _histT[newest];
            float nx = _histX[newest];
            float ny = _histY[newest];

            // 1. Find average velocity over the last ~75ms AND peak instantaneous segment velocity over last ~95ms
            //    (prevents finger-lift deceleration from killing fast throws!)
            int avgAnchor = newest;
            float peakVx = 0f, peakVy = 0f, peakSpd2 = 0f;

            for (int k = 1; k < _histCount; k++)
            {
                int idxA = (_histHead - 1 - k + len) % len;
                int idxB = (_histHead - k + len) % len;
                double age = newestT - _histT[idxA];
                if (age > 0.11) break;

                if (age <= 0.075) avgAnchor = idxA;

                double segDt = _histT[idxB] - _histT[idxA];
                if (segDt >= 0.004 && segDt <= 0.06)
                {
                    float svx = (float)((_histX[idxB] - _histX[idxA]) / segDt);
                    float svy = (float)((_histY[idxB] - _histY[idxA]) / segDt);
                    float spd2 = svx * svx + svy * svy;
                    if (spd2 > peakSpd2)
                    {
                        peakSpd2 = spd2;
                        peakVx = svx;
                        peakVy = svy;
                    }
                }
            }

            float avgVx = 0f, avgVy = 0f;
            double span = newestT - _histT[avgAnchor];
            if (span > 0.006 && span < 0.20)
            {
                avgVx = (float)((nx - _histX[avgAnchor]) / span);
                avgVy = (float)((ny - _histY[avgAnchor]) / span);
            }

            // If cursor stopped completely for >55ms before release, drop gently instead of stale throw
            int prevOne = (_histHead - 2 + len) % len;
            if (newestT - _histT[prevOne] > 0.055)
            {
                vx = avgVx * 0.45f;
                vy = avgVy * 0.45f;
                return;
            }

            // Blend 35% window average + 65% recent peak velocity, with lively 1.48x throw boost!
            float boost = 1.48f;
            vx = (avgVx * 0.35f + peakVx * 0.65f) * boost;
            vy = (avgVy * 0.35f + peakVy * 0.65f) * boost;
        }

        private void OnPointerDown(int sx, int sy)
        {
            WakeUp();
            _pointerDown = true;
            _downX = sx;
            _downY = sy;
            _downTime = _lastTimeSec;
            _hasDragged = false;
            _histCount = 0;
            _histHead = 0;
            _shakeEnergy = 0f;
            _prevDragDx = 0f;
            RecordPointerHistory(sx, sy, _lastTimeSec);

            float hitU, hitV;
            Mesh.HitTestScreenPoint(sx, sy, 18f, out hitU, out hitV);
            Mesh.BeginGrab(sx, sy, hitU, hitV);
            Window.BeginPointerCapture();

            _surprisedTimer = Math.Max(_surprisedTimer, 0.24f);
            _sound.Play(CatSoundKind.Pickup, _settings.SoundEnabled, _lastTimeSec);
        }

        private void OnPointerMove(int sx, int sy)
        {
            if (!_pointerDown) return;

            float dxFromDown = sx - _downX;
            float dyFromDown = sy - _downY;
            if (!_hasDragged && (dxFromDown * dxFromDown + dyFromDown * dyFromDown) > 64f)
            {
                _hasDragged = true;
            }

            // Detect vigorous shaking while lifted!
            if (_histCount > 0)
            {
                int prevIdx = (_histHead - 1 + _histX.Length) % _histX.Length;
                float stepDx = sx - _histX[prevIdx];
                if (Math.Abs(stepDx) > 10f && ((stepDx > 0f && _prevDragDx < -10f) || (stepDx < 0f && _prevDragDx > 10f)))
                {
                    _shakeEnergy += 1.0f;
                }
                if (Math.Abs(stepDx) > 6f) _prevDragDx = stepDx;
            }

            RecordPointerHistory(sx, sy, _lastTimeSec);
            Mesh.UpdateGrabTarget(sx, sy);
        }

        private void OnPointerUp(int sx, int sy)
        {
            if (!_pointerDown) return;
            _pointerDown = false;
            RecordPointerHistory(sx, sy, _lastTimeSec);

            double heldSec = _lastTimeSec - _downTime;
            float scale = Mesh.PetWidth / 160f;

            if (!_hasDragged && heldSec < 0.22)
            {
                // Quick click = 戳一戳 (Cute tactile poke + squishy dimple + little in-place bounce!)
                Mesh.EndGrab(0f, 0f);
                Mesh.ApplyInPlaceRipple(sx, sy, (Mesh.ComX - sx) * 5.2f, 240f * scale, 0.36f);
                Mesh.ApplySquishWave(170f * scale);
                _surprisedTimer = 0.26f;
                _happyTimer = 0.65f;
                Particles.SpawnSparkle(sx, sy, scale, 3);
                _sound.Play(CatSoundKind.Boop, _settings.SoundEnabled, _lastTimeSec);
            }
            else
            {
                float tvx, tvy;
                ComputeThrowVelocity(out tvx, out tvy);
                Mesh.EndGrab(tvx, tvy);
                float spd = (float)Math.Sqrt(tvx * tvx + tvy * tvy);
                if (spd > 950f * scale)
                {
                    _surprisedTimer = 0.65f;
                    Particles.SpawnSweatdrop(Mesh.ComX, Mesh.MinY, scale);
                    Particles.SpawnSparkle(Mesh.ComX, Mesh.ComY, scale, 3);
                }
                else if (_shakeEnergy > 2.2f)
                {
                    _dizzyTimer = 1.6f;
                }
            }
        }

        private void OnDoubleClick(int sx, int sy)
        {
            WakeUp();
            if (_pointerDown)
            {
                _pointerDown = false;
                Window.EndPointerCapture();
                Mesh.EndGrab(0f, 0f);
            }
            float scale = Mesh.PetWidth / 160f;
            float dir = (_rng.Next(2) == 0) ? -1f : 1f;
            Mesh.ApplyHopLaunch(dir * 140f * scale, -640f * scale);
            Mesh.ApplySquishWave(210f * scale);
            _happyTimer = 1.8f;
            _blushAmount = Math.Min(1f, _blushAmount + 0.65f);
            for (int i = 0; i < 3; i++)
            {
                Particles.SpawnHeart(Mesh.ComX, Mesh.MinY - 8f * scale, scale);
            }
            Particles.SpawnSparkle(sx, sy, scale, 4);
            _sound.Play(CatSoundKind.Purr, _settings.SoundEnabled, _lastTimeSec);
        }

        public void Update(float dt, double nowSec, Rectangle[] workAreas, List<LedgeSegment> ledges, List<CatAgent> allCats)
        {
            _lastTimeSec = nowSec;
            float scale = Mesh.PetWidth / 160f;
            Rectangle curWorkArea = Win32.FindMonitorForPoint(workAreas, Mesh.ComX, Mesh.ComY);

            // Special dreamy powder-dissolve exit sequence!
            if (_isDissolving)
            {
                _dissolveTime += dt;
                float prevProg = _dissolveProgress;
                const float sweepDuration = 0.52f;
                _dissolveProgress = Math.Min(1.05f, _dissolveTime / sweepDuration);

                // Gentle dreamy upward float while crumbling into powder
                for (int i = 0; i < Mesh.NodeCount; i++)
                {
                    Mesh.Y[i] -= 18f * scale * dt;
                    Mesh.X[i] += _dissolveWindDir * 10f * scale * dt;
                }

                PremulTexture dTex = _textures.Get(_dissolveExpr, _settings.DynamicExpressions);
                if (prevProg < 1.02f)
                {
                    EmitDissolveBandGrains(dTex, prevProg, _dissolveProgress);
                }
                Particles.Update(dt);

                float effBlush = _textures.SupportsCheekBlush ? _blushAmount : 0f;
                Renderer.Render(Mesh, dTex, Particles, _dissolveWinX, _dissolveWinY, effBlush, curWorkArea.Bottom, true, _dissolveProgress);
                Window.CommitFrame(_dissolveWinX, _dissolveWinY, Renderer);

                if (_dissolveProgress >= 1.0f && (Particles.Items.Count == 0 || _dissolveTime >= 1.18f))
                {
                    _isDissolveFinished = true;
                }
                return;
            }

            // 1. Timers decay
            if (_happyTimer > 0f) _happyTimer = Math.Max(0f, _happyTimer - dt);
            if (_surprisedTimer > 0f) _surprisedTimer = Math.Max(0f, _surprisedTimer - dt);
            if (_dizzyTimer > 0f) _dizzyTimer = Math.Max(0f, _dizzyTimer - dt);
            if (_petHeartCooldown > 0f) _petHeartCooldown = Math.Max(0f, _petHeartCooldown - dt);
            if (_petPurrCooldown > 0f) _petPurrCooldown = Math.Max(0f, _petPurrCooldown - dt);
            if (_hoverRippleCooldown > 0f) _hoverRippleCooldown = Math.Max(0f, _hoverRippleCooldown - dt);
            if (_shakeSweatCooldown > 0f) _shakeSweatCooldown = Math.Max(0f, _shakeSweatCooldown - dt);
            if (_socialHeartCooldown > 0f) _socialHeartCooldown = Math.Max(0f, _socialHeartCooldown - dt);
            if (_collisionReactCooldown > 0f) _collisionReactCooldown = Math.Max(0f, _collisionReactCooldown - dt);
            if (SocialCooldown > 0f) SocialCooldown = Math.Max(0f, SocialCooldown - dt);

            _shakeEnergy = Math.Max(0f, _shakeEnergy - dt * 2.4f);

            // Decay stack timers if no longer stacked
            if (!Mesh.IsStackedOnCat) StackRideTimer = Math.Max(0f, StackRideTimer - dt * 3f);
            StackCarryTimer = Math.Max(0f, StackCarryTimer - dt * 0.4f);

            // Handle shaking reaction while picked up
            if (Mesh.IsGrabbed)
            {
                _idleSinceInteract = 0f;
                if (_shakeEnergy > 2.4f)
                {
                    _dizzyTimer = 0.85f;
                    if (_shakeSweatCooldown <= 0f)
                    {
                        _shakeSweatCooldown = 0.28f;
                        Particles.SpawnSweatdrop(Mesh.ComX, Mesh.MinY, scale);
                    }
                }
                else if (Mesh.GrabStretchAmount > 0.30f)
                {
                    _surprisedTimer = Math.Max(_surprisedTimer, 0.12f);
                }
            }

            // 2. Global cursor hover interaction:
            //    When resting on the ground, cursor hovering ONLY causes in-place soft jelly squish/petting —
            //    it NEVER pushes or scares the wum into running away!
            _isBeingPetted = false;
            bool cursorNearGrounded = false;
            Win32.POINT curPt;
            bool hasCursor = Win32.GetCursorPos(out curPt);
            if (hasCursor)
            {
                float curX = curPt.X;
                float curY = curPt.Y;
                float dcxCur = curX - Mesh.ComX;
                float dcyCur = curY - Mesh.ComY;
                float distToCur = (float)Math.Sqrt(dcxCur * dcxCur + dcyCur * dcyCur);

                // If cursor is close/hovering over a grounded wum, hold still politely so it won't hop away right before you pet/grab it!
                if (Mesh.IsGrounded && !Mesh.IsGrabbed && distToCur < Mesh.PetWidth * 1.15f)
                {
                    cursorNearGrounded = true;
                }

                if (_hasPrevCursor)
                {
                    float dx = curX - _prevCurX;
                    float dy = curY - _prevCurY;
                    float dist = (float)Math.Sqrt(dx * dx + dy * dy);
                    float speed = dist / Math.Max(0.004f, dt);

                    bool leftBtnDown = (Win32.GetAsyncKeyState(Win32.VK_LBUTTON) & 0x8000) != 0;
                    if (_settings.HoverInteract && !_settings.ClickThrough && !Window.SuspendHitTest && !Mesh.IsGrabbed && !leftBtnDown)
                    {
                        float hu, hv;
                        if (Mesh.HitTestScreenPoint(curX, curY, 4f, out hu, out hv))
                        {
                            if (speed > 540f * scale)
                            {
                                // Fast brush while grounded: juicy IN-PLACE jelly wobble/dent (zero translational launch!)
                                WakeUp();
                                float impX = Clamp(dx / Math.Max(0.006f, dt) * 0.24f, -360f * scale, 360f * scale);
                                float impY = Clamp(dy / Math.Max(0.006f, dt) * 0.22f, -280f * scale, 280f * scale);
                                Mesh.ApplyInPlaceRipple(curX, curY, impX, impY, 0.34f);

                                if (_hoverRippleCooldown <= 0f)
                                {
                                    _hoverRippleCooldown = 0.26f;
                                    Particles.SpawnSparkle(curX, curY, scale, 2);
                                    _sound.Play(CatSoundKind.Boop, _settings.SoundEnabled, nowSec);
                                }
                            }
                            else if (speed > 24f * scale && speed <= 540f * scale)
                            {
                                // Gentle rubbing / stroking = 摸两下 (Soft in-place petting!)
                                WakeUp();
                                Mesh.ApplyPetBrush(curX, curY, dx, dy, dt);
                                _petAccum = Math.Min(1.5f, _petAccum + dt * 1.55f);
                                if (_petAccum > 0.20f)
                                {
                                    _isBeingPetted = true;
                                    _happyTimer = Math.Max(_happyTimer, 0.55f);
                                    if (_petHeartCooldown <= 0f)
                                    {
                                        _petHeartCooldown = 0.30f;
                                        Particles.SpawnHeart(curX, Math.Min(curY, Mesh.MinY) - 6f * scale, scale);
                                    }
                                    if (_petPurrCooldown <= 0f)
                                    {
                                        _petPurrCooldown = 1.05f;
                                        _sound.Play(CatSoundKind.Purr, _settings.SoundEnabled, nowSec);
                                    }
                                }
                            }
                        }
                    }

                    // Gentle curious head-tilt & smooth horizontal turn toward nearby cursor when calmly idle!
                    if (_aiState == PetAiState.Idle && !Mesh.IsGrabbed && !_isBeingPetted)
                    {
                        if (distToCur < Mesh.PetWidth * 2.8f)
                        {
                            Mesh.TargetTiltBias = Clamp(dcxCur / (Mesh.PetWidth * 3.5f), -0.14f, 0.14f);
                            if (Math.Abs(dcxCur) > Mesh.PetWidth * 0.55f)
                            {
                                RequestFacingLeft(dcxCur < 0f, false);
                            }
                        }
                        else
                        {
                            Mesh.TargetTiltBias = 0f;
                        }
                    }
                }
                _prevCurX = curX;
                _prevCurY = curY;
                _hasPrevCursor = true;
            }

            if (!_isBeingPetted)
            {
                _petAccum = Math.Max(0f, _petAccum - dt * 0.85f);
            }

            // Smooth blush fade
            float targetBlush = _isBeingPetted ? 1.0f : ((_aiState == PetAiState.SocialNuzzle || _aiState == PetAiState.Dance) ? 0.88f : (_happyTimer > 0.1f ? 0.65f : 0.0f));
            _blushAmount += (targetBlush - _blushAmount) * Math.Min(1f, dt * 6.5f);

            // 3. Autonomous Desktop Pet AI & Wum-to-Wum Social Interactions!
            UpdateAi(dt, nowSec, curWorkArea, workAreas, ledges, allCats, cursorNearGrounded, hasCursor ? curPt.X : Mesh.ComX, hasCursor ? curPt.Y : Mesh.ComY);

            // Smooth horizontal flip animation + face motion direction when bouncing fast through air
            if (!Mesh.IsGrabbed && !Mesh.IsGrounded && _aiState != PetAiState.SocialNuzzle && Math.Abs(Mesh.ComVx) > 260f * scale)
            {
                RequestFacingLeft(Mesh.ComVx < 0f, false);
            }
            UpdateTurnAnimation(dt);

            // 4. Step Soft-Body Jelly Physics across ALL connected monitors!
            Mesh.Step(dt, workAreas, ledges, _settings.WindowLedges, (float)nowSec);
            curWorkArea = Win32.FindMonitorForPoint(workAreas, Mesh.ComX, Mesh.ComY);

            // Landing reaction (juicy puff + sound + wobble!)
            if (Mesh.LastImpactSpeed > 340f * scale && !Mesh.IsGrabbed)
            {
                if (Mesh.IsGrounded)
                {
                    Particles.SpawnLandingPuff(Mesh.ComX, Mesh.MaxY, scale);
                }
                if (Mesh.LastImpactSpeed > 520f * scale)
                {
                    _sound.Play(CatSoundKind.Land, _settings.SoundEnabled, nowSec);
                    if (Mesh.LastImpactSpeed > 1100f * scale)
                    {
                        _dizzyTimer = Math.Max(_dizzyTimer, 0.85f);
                        Particles.SpawnSparkle(Mesh.ComX, Mesh.ComY, scale, 4);
                    }
                }
            }

            // 5. Natural eye blinking
            _blinkTimer -= dt;
            if (_blinkTimer <= 0f)
            {
                _blinkRemain = 0.13f;
                _blinkTimer = 2.6f + (float)_rng.NextDouble() * 3.4f;
            }
            if (_blinkRemain > 0f) _blinkRemain -= dt;

            // 6. Update particles
            Particles.Update(dt);

            // 7. Render into zero-copy DIB & commit atomically via UpdateLayeredWindow
            CatExpression expr = ChooseExpression();
            PremulTexture tex = _textures.Get(expr, _settings.DynamicExpressions);

            int half = Renderer.CanvasSize / 2;
            float bboxCx = 0.5f * (Mesh.MinX + Mesh.MaxX);
            float bboxCy = 0.5f * (Mesh.MinY + Mesh.MaxY);
            int winX = (int)Math.Round(bboxCx - half);
            int winY = (int)Math.Round(bboxCy - half);

            // Find closest floor/ledge underneath the wum for the contact shadow
            float shadowY = curWorkArea.Bottom;
            if (_settings.WindowLedges && ledges != null)
            {
                for (int i = 0; i < ledges.Count; i++)
                {
                    LedgeSegment seg = ledges[i];
                    if (Mesh.ComX >= seg.Left && Mesh.ComX <= seg.Right && seg.Top >= Mesh.MaxY - 20f && seg.Top < shadowY)
                    {
                        shadowY = seg.Top;
                    }
                }
            }

            float renderBlush = _textures.SupportsCheekBlush ? _blushAmount : 0f;
            Renderer.Render(Mesh, tex, Particles, winX, winY, renderBlush, shadowY, !Mesh.IsStackedOnCat, 0f);
            Window.CommitFrame(winX, winY, Renderer);
        }

        private void UpdateAi(float dt, double nowSec, Rectangle workArea, Rectangle[] allWorkAreas, List<LedgeSegment> ledges, List<CatAgent> allCats, bool cursorNearGrounded, float curX, float curY)
        {
            float scale = Mesh.PetWidth / 160f;
            _stateElapsed += dt;

            // Reset melt gradually unless actively melting
            float meltTarget = (_aiState == PetAiState.Melting && !Mesh.IsGrabbed && !_isBeingPetted) ? 1.0f : 0.0f;
            Mesh.MeltFactor += (meltTarget - Mesh.MeltFactor) * Math.Min(1f, dt * 3.8f);

            if (Mesh.IsGrabbed)
            {
                Mesh.TargetSquashX = 1.0f;
                Mesh.TargetSquashY = 1.0f;
                Mesh.TargetTiltBias = 0f;
                _socialTarget = null;
                _aiState = PetAiState.Idle;
                _aiTimer = 1.6f;
                return;
            }

            if (_isBeingPetted)
            {
                // Cozy purring squish when petted!
                float purr = (float)Math.Sin(nowSec * 22.0) * 0.018f;
                Mesh.TargetSquashX = 1.08f + purr;
                Mesh.TargetSquashY = 0.92f - purr;
                Mesh.TargetTiltBias = 0f;
                _socialTarget = null;
                _aiState = PetAiState.Idle;
                _aiTimer = 2.0f;
                return;
            }

            // Optional "追着鼠标跑" fun mode!
            if (_settings.ChaseCursor && Mesh.IsGrounded && _aiState != PetAiState.PreJump)
            {
                float dcx = curX - Mesh.ComX;
                if (Math.Abs(dcx) > Mesh.PetWidth * 1.15f)
                {
                    _hopDir = dcx > 0f ? 1 : -1;
                    _hopPower = Math.Min(1.2f, Math.Abs(dcx) / (Mesh.PetWidth * 3.2f) + 0.55f);
                    _aiState = PetAiState.PreJump;
                    _aiTimer = 0.14f;
                    _comboHopsLeft = 0;
                    return;
                }
                else
                {
                    _happyTimer = Math.Max(_happyTimer, 0.25f);
                }
            }

            if (!_settings.AutoHop)
            {
                Mesh.TargetSquashX = 1.0f;
                Mesh.TargetSquashY = 1.0f;
                _aiState = PetAiState.Idle;
                return;
            }

            _idleSinceInteract += dt;

            switch (_aiState)
            {
                case PetAiState.Idle:
                    Mesh.TargetSquashX = 1.0f;
                    Mesh.TargetSquashY = 1.0f;
                    if (!Mesh.IsGrounded) break;

                    // If user moved mouse over/near a resting wum, wait patiently instead of hopping away!
                    if (cursorNearGrounded)
                    {
                        if (_aiTimer < 0.7f) _aiTimer = 0.7f;
                        break;
                    }

                    // Drift into a cozy nap if left alone for ~34s
                    if (_idleSinceInteract > 34f && _rng.NextDouble() < dt * 0.18)
                    {
                        _aiState = PetAiState.Sleeping;
                        _aiTimer = 10f + (float)_rng.NextDouble() * 12f;
                        _sleepZTimer = 0.4f;
                        break;
                    }

                    _aiTimer -= dt;
                    if (_aiTimer <= 0f)
                    {
                        PickNextIdleBehavior(workArea, allWorkAreas, ledges, allCats);
                    }
                    break;

                case PetAiState.PreJump:
                    RequestFacingLeft(_hopDir < 0, false);
                    Mesh.TargetSquashX = 1.18f;
                    Mesh.TargetSquashY = 0.80f;
                    Mesh.TargetTiltBias = _hopDir * 0.12f;
                    _aiTimer -= dt;
                    if (_aiTimer <= 0f)
                    {
                        float vx = _hopDir * (190f + (float)_rng.NextDouble() * 195f) * _hopPower * scale;
                        float vy = -(470f + (float)_rng.NextDouble() * 240f) * _hopPower * scale;

                        if (Mesh.StandingWindowHwnd != IntPtr.Zero && _rng.NextDouble() < 0.25)
                        {
                            Mesh.IgnoreLedgeTimer = 0.45f;
                            vy = -340f * scale;
                        }

                        Mesh.ApplyHopLaunch(vx, vy);
                        Particles.SpawnLandingPuff(Mesh.ComX, Mesh.MaxY, scale * 0.85f);
                        _sound.Play(CatSoundKind.Hop, _settings.SoundEnabled, nowSec);
                        Mesh.TargetSquashX = 0.88f;
                        Mesh.TargetSquashY = 1.15f;
                        _aiState = PetAiState.Hopping;
                        _aiTimer = 0.30f;
                    }
                    break;

                case PetAiState.Hopping:
                    Mesh.TargetSquashX = 1.0f;
                    Mesh.TargetSquashY = 1.0f;
                    Mesh.TargetTiltBias = Clamp(Mesh.ComVx / (Mesh.PetWidth * 6f), -0.18f, 0.18f);
                    _aiTimer -= dt;
                    if (_aiTimer <= 0f && Mesh.IsGrounded)
                    {
                        if (_comboHopsLeft > 0 && !cursorNearGrounded)
                        {
                            _comboHopsLeft--;
                            if (IsBlockedOuterEdge(allWorkAreas, Mesh.ComX - Mesh.PetWidth * 1.1f, Mesh.ComY)) _hopDir = 1;
                            else if (IsBlockedOuterEdge(allWorkAreas, Mesh.ComX + Mesh.PetWidth * 1.1f, Mesh.ComY)) _hopDir = -1;
                            _hopPower = 0.78f + (float)_rng.NextDouble() * 0.38f;
                            _aiState = PetAiState.PreJump;
                            _aiTimer = 0.16f;
                        }
                        else
                        {
                            _aiState = PetAiState.Idle;
                            _aiTimer = 1.6f + (float)_rng.NextDouble() * 2.8f;
                        }
                    }
                    break;

                case PetAiState.Waddling:
                    if (cursorNearGrounded)
                    {
                        _aiState = PetAiState.Idle;
                        _aiTimer = 1.5f;
                        break;
                    }
                    RequestFacingLeft(_hopDir < 0, false);
                    Mesh.TargetTiltBias = _hopDir * 0.08f;
                    _waddleStepTimer -= dt;
                    if (_waddleStepTimer <= 0f && Mesh.IsGrounded)
                    {
                        if (_waddleStepsLeft <= 0 ||
                            (_hopDir < 0 && IsBlockedOuterEdge(allWorkAreas, Mesh.ComX - Mesh.PetWidth, Mesh.ComY)) ||
                            (_hopDir > 0 && IsBlockedOuterEdge(allWorkAreas, Mesh.ComX + Mesh.PetWidth, Mesh.ComY)))
                        {
                            Mesh.TargetSquashX = 1.0f;
                            Mesh.TargetSquashY = 1.0f;
                            _aiState = PetAiState.Idle;
                            _aiTimer = 1.8f + (float)_rng.NextDouble() * 2.5f;
                            break;
                        }
                        _waddleStepsLeft--;
                        _waddleStepTimer = 0.34f;
                        Mesh.ApplyHopLaunch(_hopDir * 155f * scale, -245f * scale);
                        Mesh.TargetSquashX = 1.08f;
                        Mesh.TargetSquashY = 0.92f;
                    }
                    break;

                case PetAiState.Melting:
                    Mesh.TargetSquashX = 1.0f;
                    Mesh.TargetSquashY = 1.0f;
                    Mesh.TargetTiltBias = 0f;
                    _aiTimer -= dt;
                    if (_aiTimer <= 0f)
                    {
                        _aiState = PetAiState.Idle;
                        _aiTimer = 2.0f + (float)_rng.NextDouble() * 2.2f;
                        Mesh.ApplyHopLaunch(0f, -260f * scale);
                        Mesh.ApplySquishWave(150f * scale);
                        Particles.SpawnSparkle(Mesh.ComX, Mesh.MinY, scale, 2);
                        _sound.Play(CatSoundKind.Boop, _settings.SoundEnabled, nowSec);
                    }
                    break;

                case PetAiState.Sleeping:
                    float napBreath = (float)Math.Sin(nowSec * 1.45);
                    Mesh.TargetSquashX = 1.06f + 0.03f * napBreath;
                    Mesh.TargetSquashY = 0.93f - 0.03f * napBreath;
                    Mesh.TargetTiltBias = 0f;
                    _sleepZTimer -= dt;
                    if (_sleepZTimer <= 0f)
                    {
                        _sleepZTimer = 1.55f + (float)_rng.NextDouble() * 0.6f;
                        Particles.SpawnSleepZ(Mesh.ComX + Mesh.PetWidth * 0.25f, Mesh.MinY + 6f * scale, scale);
                    }
                    _aiTimer -= dt;
                    if (_aiTimer <= 0f)
                    {
                        _idleSinceInteract = 0f;
                        _aiState = PetAiState.Idle;
                        _aiTimer = 1.5f;
                        Mesh.ApplySquishWave(120f * scale);
                    }
                    break;

                case PetAiState.Stretching:
                    // 伸懒腰: slow comfy tall stretch -> tiny cozy shiver -> relaxing plush boing!
                    if (_stateElapsed < 1.15f)
                    {
                        float p = Math.Min(1f, _stateElapsed / 0.75f);
                        float shiver = (_stateElapsed > 0.70f) ? (float)Math.Sin(_stateElapsed * 36f) * 0.025f : 0f;
                        Mesh.TargetSquashX = 1.0f - 0.19f * p + shiver;
                        Mesh.TargetSquashY = 1.0f + 0.30f * p - shiver;
                        Mesh.TargetTiltBias = (float)Math.Sin(_stateElapsed * 2.5f) * 0.05f;
                    }
                    else
                    {
                        Mesh.TargetSquashX = 1.0f;
                        Mesh.TargetSquashY = 1.0f;
                        Mesh.TargetTiltBias = 0f;
                        Mesh.ApplySquishWave(155f * scale);
                        _happyTimer = 0.85f;
                        Particles.SpawnSparkle(Mesh.ComX, Mesh.MinY, scale, 3);
                        _sound.Play(CatSoundKind.Boop, _settings.SoundEnabled, nowSec);
                        _aiState = PetAiState.Idle;
                        _aiTimer = 2.0f + (float)_rng.NextDouble() * 2.5f;
                    }
                    break;

                case PetAiState.EarWiggle:
                    // 抖耳朵 & 果冻摇晃!
                    Mesh.TargetSquashX = 1.0f;
                    Mesh.TargetSquashY = 1.0f;
                    _subActionTimer -= dt;
                    if (_subActionTimer <= 0f)
                    {
                        _subActionTimer = 0.13f;
                        _subActionStep++;
                        float sign = (_subActionStep % 2 == 0) ? 1f : -1f;
                        Mesh.ApplyEarWiggle(230f * scale, sign);
                        Mesh.ApplyShearShimmy(sign * 145f * scale);
                        if (_subActionStep == 2 || _subActionStep == 5)
                        {
                            Particles.SpawnSparkle(Mesh.ComX + sign * Mesh.PetWidth * 0.35f, Mesh.MinY + 12f * scale, scale, 1);
                        }
                    }
                    _aiTimer -= dt;
                    if (_aiTimer <= 0f)
                    {
                        _aiState = PetAiState.Idle;
                        _aiTimer = 1.8f + (float)_rng.NextDouble() * 2.4f;
                    }
                    break;

                case PetAiState.LookAround:
                    // 左右反转张望卖萌!
                    if (_stateElapsed < 0.90f)
                    {
                        RequestFacingLeft(true, false);
                        Mesh.TargetTiltBias = -0.22f;
                        Mesh.TargetSquashX = 1.03f;
                        Mesh.TargetSquashY = 0.98f;
                    }
                    else if (_stateElapsed < 1.80f)
                    {
                        RequestFacingLeft(false, false);
                        Mesh.TargetTiltBias = 0.22f;
                        Mesh.TargetSquashX = 1.03f;
                        Mesh.TargetSquashY = 0.98f;
                    }
                    else if (_stateElapsed < 2.25f)
                    {
                        Mesh.TargetTiltBias = 0f;
                        Mesh.TargetSquashX = 1.0f;
                        Mesh.TargetSquashY = 1.0f;
                    }
                    else
                    {
                        Mesh.ApplySquishWave(125f * scale);
                        _happyTimer = 0.7f;
                        _aiState = PetAiState.Idle;
                        _aiTimer = 1.8f + (float)_rng.NextDouble() * 2.4f;
                    }
                    break;

                case PetAiState.Somersault:
                    // 开心原地翻跟头 (crouch -> 360° squishy spin flip -> juicy landing!)
                    if (_subActionStep == 0)
                    {
                        Mesh.TargetSquashX = 1.22f;
                        Mesh.TargetSquashY = 0.76f;
                        _aiTimer -= dt;
                        if (_aiTimer <= 0f)
                        {
                            _subActionStep = 1;
                            Mesh.TargetSquashX = 1.0f;
                            Mesh.TargetSquashY = 1.0f;
                            Mesh.ApplyHopLaunch(_hopDir * 135f * scale, -690f * scale);
                            Mesh.ApplyWholeBodyImpulse(0f, 0f, _hopDir * 13.5f);
                            _happyTimer = 1.4f;
                            Particles.SpawnSparkle(Mesh.ComX, Mesh.ComY, scale, 4);
                            Particles.SpawnLandingPuff(Mesh.ComX, Mesh.MaxY, scale);
                            _sound.Play(CatSoundKind.Hop, _settings.SoundEnabled, nowSec);
                            _aiTimer = 0.42f;
                        }
                    }
                    else
                    {
                        _aiTimer -= dt;
                        if (_aiTimer <= 0f && Mesh.IsGrounded)
                        {
                            _aiState = PetAiState.Idle;
                            _aiTimer = 2.0f + (float)_rng.NextDouble() * 2.6f;
                        }
                    }
                    break;

                case PetAiState.Dance:
                    // 开心摇摆舞: rhythmic left-right jelly groove!
                    float beat = (float)Math.Sin(_stateElapsed * 10.5f);
                    Mesh.TargetTiltBias = beat * 0.20f;
                    Mesh.TargetSquashX = 1.0f + Math.Abs(beat) * 0.11f;
                    Mesh.TargetSquashY = 1.0f - Math.Abs(beat) * 0.10f;
                    _subActionTimer -= dt;
                    if (_subActionTimer <= 0f)
                    {
                        _subActionTimer = 0.30f;
                        _subActionStep++;
                        float side = (_subActionStep % 2 == 0) ? 1f : -1f;
                        Mesh.ApplyShearShimmy(side * 160f * scale);
                        Mesh.ApplyEarWiggle(150f * scale, side);
                        if (_subActionStep % 2 == 0)
                        {
                            Particles.SpawnSparkle(Mesh.ComX + side * Mesh.PetWidth * 0.35f, Mesh.MinY, scale, 1);
                        }
                        if (_subActionStep % 3 == 0)
                        {
                            Particles.SpawnHeart(Mesh.ComX, Mesh.MinY - 10f * scale, scale);
                        }
                    }
                    _aiTimer -= dt;
                    if (_aiTimer <= 0f)
                    {
                        Mesh.TargetTiltBias = 0f;
                        Mesh.TargetSquashX = 1.0f;
                        Mesh.TargetSquashY = 1.0f;
                        _aiState = PetAiState.Idle;
                        _aiTimer = 2.2f + (float)_rng.NextDouble() * 2.4f;
                    }
                    break;

                case PetAiState.Sneeze:
                    // 可爱打小喷嚏: slow inhale back -> sudden ACHOO forward squish + recoil!
                    if (_subActionStep == 0)
                    {
                        float p = Math.Min(1f, _stateElapsed / 0.55f);
                        Mesh.TargetSquashX = 0.94f - 0.05f * p;
                        Mesh.TargetSquashY = 1.04f + 0.12f * p;
                        Mesh.TargetTiltBias = -_hopDir * 0.20f * p;
                        _surprisedTimer = Math.Max(_surprisedTimer, 0.12f);
                        if (_stateElapsed >= 0.58f)
                        {
                            _subActionStep = 1;
                            Mesh.TargetSquashX = 1.24f;
                            Mesh.TargetSquashY = 0.76f;
                            Mesh.TargetTiltBias = _hopDir * 0.22f;
                            Mesh.ApplyHopLaunch(-_hopDir * 115f * scale, -240f * scale);
                            Mesh.ApplySquishWave(220f * scale);
                            _dizzyTimer = 0.42f;
                            Particles.SpawnLandingPuff(Mesh.ComX + _hopDir * Mesh.PetWidth * 0.35f, Mesh.ComY, scale);
                            Particles.SpawnSparkle(Mesh.ComX + _hopDir * Mesh.PetWidth * 0.4f, Mesh.ComY - 12f * scale, scale, 2);
                            _sound.Play(CatSoundKind.Boop, _settings.SoundEnabled, nowSec);
                            _aiTimer = 0.65f;
                        }
                    }
                    else
                    {
                        Mesh.TargetSquashX = 1.0f;
                        Mesh.TargetSquashY = 1.0f;
                        Mesh.TargetTiltBias = 0f;
                        _aiTimer -= dt;
                        if (_aiTimer <= 0f)
                        {
                            _aiState = PetAiState.Idle;
                            _aiTimer = 2.0f + (float)_rng.NextDouble() * 2.5f;
                        }
                    }
                    break;

                case PetAiState.SocialApproach:
                    // 跑去和另一只 wum 互动（贴贴蹭蹭 或 叠罗汉！）
                    if (_socialTarget == null || _socialTarget.Mesh.IsGrabbed || _stateElapsed > 4.5f)
                    {
                        _socialTarget = null;
                        _aiState = PetAiState.Idle;
                        _aiTimer = 1.8f;
                        break;
                    }
                    float sdx = _socialTarget.Mesh.ComX - Mesh.ComX;
                    float sdy = _socialTarget.Mesh.ComY - Mesh.ComY;
                    float sdist = Math.Abs(sdx);
                    _hopDir = sdx >= 0f ? 1 : -1;
                    RequestFacingLeft(_hopDir < 0, false);

                    if (_socialWantStack && sdist < Mesh.PetWidth * 1.65f && Math.Abs(sdy) < Mesh.PetHeight * 1.2f && Mesh.IsGrounded)
                    {
                        // Launch a cute arc right onto the partner wum's head!
                        _aiState = PetAiState.SocialStackJump;
                        _aiTimer = 0.20f;
                        _stateElapsed = 0f;
                        break;
                    }

                    if (!_socialWantStack && sdist < Mesh.PetWidth * 0.98f && Math.Abs(sdy) < Mesh.PetHeight * 0.9f && Mesh.IsGrounded)
                    {
                        // Arrived next to partner! Lock strictly face-to-face for cuddly nuzzling!
                        float dur = 2.6f + (float)_rng.NextDouble() * 1.4f;
                        bool iAmOnLeft = (Mesh.ComX <= _socialTarget.Mesh.ComX);
                        TriggerStartNuzzle(_socialTarget, dur, !iAmOnLeft);
                        _socialTarget.TriggerStartNuzzle(this, dur, iAmOnLeft);
                        _sound.Play(CatSoundKind.Purr, _settings.SoundEnabled, nowSec);
                        break;
                    }

                    if (Mesh.IsGrounded && _subActionTimer <= 0f)
                    {
                        _subActionTimer = 0.45f;
                        float stepVx = Clamp(sdx * 1.55f, -340f * scale, 340f * scale);
                        Mesh.ApplyHopLaunch(stepVx, -390f * scale);
                        _sound.Play(CatSoundKind.Hop, _settings.SoundEnabled, nowSec);
                    }
                    else
                    {
                        _subActionTimer -= dt;
                    }
                    break;

                case PetAiState.SocialStackJump:
                    // 蓄力跳上另一只 wum 的头顶叠罗汉！
                    if (_socialTarget == null || _socialTarget.Mesh.IsGrabbed)
                    {
                        _socialTarget = null;
                        _aiState = PetAiState.Idle;
                        _aiTimer = 1.5f;
                        break;
                    }
                    Mesh.TargetSquashX = 1.20f;
                    Mesh.TargetSquashY = 0.78f;
                    _aiTimer -= dt;
                    if (_aiTimer <= 0f)
                    {
                        float tx = _socialTarget.Mesh.ComX - Mesh.ComX;
                        // Parabolic arc aimed right above partner's head
                        float flightT = 0.48f;
                        float launchVx = Clamp(tx / flightT, -380f * scale, 380f * scale);
                        float launchVy = -(610f + Math.Max(0f, Mesh.ComY - _socialTarget.Mesh.ComY) * 1.6f) * scale;
                        Mesh.ApplyHopLaunch(launchVx, launchVy);
                        Particles.SpawnLandingPuff(Mesh.ComX, Mesh.MaxY, scale);
                        _sound.Play(CatSoundKind.Hop, _settings.SoundEnabled, nowSec);
                        Mesh.TargetSquashX = 0.88f;
                        Mesh.TargetSquashY = 1.15f;
                        _aiState = PetAiState.Hopping;
                        _aiTimer = 0.35f;
                        SocialCooldown = 7.0f;
                        _socialTarget.SocialCooldown = 5.0f;
                        _socialTarget = null;
                    }
                    break;

                case PetAiState.SocialNuzzle:
                    // 两只 wum 固定面对面靠在一起软软贴贴蹭蹭 + 冒爱心！
                    if (_socialTarget == null || _socialTarget.Mesh.IsGrabbed)
                    {
                        _socialTarget = null;
                        _aiState = PetAiState.Idle;
                        _aiTimer = 1.5f;
                        break;
                    }
                    float ndx = _socialTarget.Mesh.ComX - Mesh.ComX;
                    // Only swap locked facing if they clearly crossed past each other (hysteresis avoids cheek-bump flicker)
                    if (_nuzzleFacingLeft && ndx > Mesh.PetWidth * 0.35f) _nuzzleFacingLeft = false;
                    else if (!_nuzzleFacingLeft && ndx < -Mesh.PetWidth * 0.35f) _nuzzleFacingLeft = true;

                    float leanDir = _nuzzleFacingLeft ? -1f : 1f;
                    RequestFacingLeft(_nuzzleFacingLeft, true);
                    float rub = (float)Math.Sin(_stateElapsed * 7.5f);
                    Mesh.TargetTiltBias = leanDir * (0.18f + 0.06f * rub);
                    Mesh.TargetSquashX = 1.07f + 0.03f * rub;
                    Mesh.TargetSquashY = 0.93f - 0.03f * rub;

                    if (Math.Abs(ndx) > Mesh.PetWidth * 0.85f && Math.Abs(ndx) < Mesh.PetWidth * 1.5f)
                    {
                        Mesh.ApplyWholeBodyImpulse(leanDir * 24f * scale * dt * 10f, 0f, 0f);
                    }

                    if (_socialHeartCooldown <= 0f)
                    {
                        _socialHeartCooldown = 0.55f;
                        float midX = 0.5f * (Mesh.ComX + _socialTarget.Mesh.ComX);
                        float midY = Math.Min(Mesh.MinY, _socialTarget.Mesh.MinY) - 6f * scale;
                        Particles.SpawnHeart(midX, midY, scale);
                    }

                    _aiTimer -= dt;
                    if (_aiTimer <= 0f)
                    {
                        Mesh.TargetTiltBias = 0f;
                        Mesh.TargetSquashX = 1.0f;
                        Mesh.TargetSquashY = 1.0f;
                        _socialTarget = null;
                        _aiState = PetAiState.Idle;
                        _aiTimer = 2.2f + (float)_rng.NextDouble() * 2.5f;
                    }
                    break;
            }
        }

        private static bool IsBlockedOuterEdge(Rectangle[] areas, float testX, float testY)
        {
            if (areas == null || areas.Length == 0) return true;
            for (int i = 0; i < areas.Length; i++)
            {
                Rectangle r = areas[i];
                if (testX >= r.Left && testX <= r.Right && testY >= r.Top && testY <= r.Bottom)
                    return false;
            }
            return true;
        }

        private void PickNextIdleBehavior(Rectangle workArea, Rectangle[] allWorkAreas, List<LedgeSegment> ledges, List<CatAgent> allCats)
        {
            _stateElapsed = 0f;
            _subActionTimer = 0f;
            _subActionStep = 0;
            float scale = Mesh.PetWidth / 160f;

            // Only force turnaround near an outer desktop wall (shared monitor seams stay open!)
            bool blockedLeft = IsBlockedOuterEdge(allWorkAreas, Mesh.ComX - Mesh.PetWidth * 1.3f, Mesh.ComY);
            bool blockedRight = IsBlockedOuterEdge(allWorkAreas, Mesh.ComX + Mesh.PetWidth * 1.3f, Mesh.ComY);
            if (blockedLeft && !blockedRight) _hopDir = 1;
            else if (blockedRight && !blockedLeft) _hopDir = -1;
            else _hopDir = (_rng.Next(2) == 0) ? -1 : 1;

            // 1. Check Wum-to-Wum social interactions if multiple wums exist!
            if (allCats != null && allCats.Count > 1 && SocialCooldown <= 0f && _rng.NextDouble() < 0.36)
            {
                CatAgent partner = FindSocialPartner(allCats);
                if (partner != null)
                {
                    float dist = Math.Abs(partner.Mesh.ComX - Mesh.ComX);
                    // Contagious nap if partner is sleeping close by!
                    if (partner.AiState == PetAiState.Sleeping && dist < Mesh.PetWidth * 2.2f && _rng.NextDouble() < 0.60)
                    {
                        _aiState = PetAiState.Sleeping;
                        _aiTimer = 9f + (float)_rng.NextDouble() * 9f;
                        _sleepZTimer = 0.6f;
                        SocialCooldown = 8.0f;
                        return;
                    }
                    // Contagious synced dance if partner is dancing nearby!
                    if (partner.AiState == PetAiState.Dance && dist < Mesh.PetWidth * 3.5f)
                    {
                        TriggerSyncDance(2.4f);
                        SocialCooldown = 7.0f;
                        return;
                    }
                    // Otherwise go nuzzle ("贴贴") or try piggyback stacking ("叠罗汉")!
                    _socialTarget = partner;
                    _socialWantStack = _rng.NextDouble() < 0.45;
                    _aiState = PetAiState.SocialApproach;
                    _aiTimer = 4.0f;
                    SocialCooldown = 6.0f;
                    return;
                }
            }

            // 2. Pick from our rich solo idle repertoire!
            double roll = _rng.NextDouble();
            if (roll < 0.34)
            {
                // Playful hop (sometimes 2-3 hops in a row or hopping up onto open windows!)
                _aiState = PetAiState.PreJump;
                _aiTimer = 0.18f;
                _hopPower = 0.80f + (float)_rng.NextDouble() * 0.48f;
                _comboHopsLeft = (_rng.NextDouble() < 0.42) ? _rng.Next(1, 3) : 0;

                if (_settings.WindowLedges && ledges != null && ledges.Count > 0 && _rng.NextDouble() < 0.35)
                {
                    for (int i = 0; i < ledges.Count; i++)
                    {
                        LedgeSegment seg = ledges[i];
                        float midX = 0.5f * (seg.Left + seg.Right);
                        float dy = Mesh.MaxY - seg.Top;
                        if (dy > 40f * scale && dy < 320f * scale && Math.Abs(midX - Mesh.ComX) < 380f * scale)
                        {
                            _hopDir = midX >= Mesh.ComX ? 1 : -1;
                            _hopPower = 1.25f;
                            _comboHopsLeft = 0;
                            break;
                        }
                    }
                }
            }
            else if (roll < 0.46)
            {
                // Cute soft waddle/scoot
                _aiState = PetAiState.Waddling;
                _waddleStepsLeft = _rng.Next(3, 6);
                _waddleStepTimer = 0.05f;
            }
            else if (roll < 0.56)
            {
                // 摊成一滩 wum 饼 (Melt into a flat pancake)
                _aiState = PetAiState.Melting;
                _aiTimer = 3.2f + (float)_rng.NextDouble() * 2.2f;
            }
            else if (roll < 0.66)
            {
                // 伸懒腰 (Big comfy stretch!)
                _aiState = PetAiState.Stretching;
                _aiTimer = 1.3f;
            }
            else if (roll < 0.75)
            {
                // 抖耳朵 & 果冻摇晃 (Ear wiggle & jelly shimmy!)
                _aiState = PetAiState.EarWiggle;
                _aiTimer = 0.95f;
            }
            else if (roll < 0.83)
            {
                // 左右歪头卖萌 (Curious look-around!)
                _aiState = PetAiState.LookAround;
                _aiTimer = 2.4f;
            }
            else if (roll < 0.90)
            {
                // 开心摇摆舞 (Happy jelly dance — nearby idle wums join in!)
                float dur = 2.4f + (float)_rng.NextDouble() * 1.1f;
                _aiState = PetAiState.Dance;
                _aiTimer = dur;
                _happyTimer = dur;
                if (allCats != null)
                {
                    for (int i = 0; i < allCats.Count; i++)
                    {
                        CatAgent other = allCats[i];
                        if (other != this && Math.Abs(other.Mesh.ComX - Mesh.ComX) < Mesh.PetWidth * 3.5f)
                        {
                            other.TriggerSyncDance(dur * 0.9f);
                        }
                    }
                }
            }
            else if (roll < 0.96)
            {
                // 开心原地翻跟头 (Playful 360° somersault flip!)
                _aiState = PetAiState.Somersault;
                _aiTimer = 0.22f;
            }
            else
            {
                // 可爱打小喷嚏 (Cute little sneeze!)
                _aiState = PetAiState.Sneeze;
                _aiTimer = 1.2f;
            }
        }

        private CatAgent FindSocialPartner(List<CatAgent> allCats)
        {
            CatAgent best = null;
            float bestDist = float.MaxValue;
            for (int i = 0; i < allCats.Count; i++)
            {
                CatAgent other = allCats[i];
                if (other == this || other.Mesh.IsGrabbed || !other.Mesh.IsGrounded) continue;
                if (other.AiState == PetAiState.SocialNuzzle || other.AiState == PetAiState.SocialStackJump) continue;
                float d = Math.Abs(other.Mesh.ComX - Mesh.ComX) + Math.Abs(other.Mesh.ComY - Mesh.ComY);
                if (d < bestDist && d < Mesh.PetWidth * 6.5f)
                {
                    bestDist = d;
                    best = other;
                }
            }
            return best;
        }

        private CatExpression ChooseExpression()
        {
            if (_dizzyTimer > 0f) return CatExpression.Dizzy;
            if (_isBeingPetted || _happyTimer > 0f || _aiState == PetAiState.SocialNuzzle || _aiState == PetAiState.Dance)
                return CatExpression.Happy;
            if (_surprisedTimer > 0f) return CatExpression.Surprised;
            if (_aiState == PetAiState.Sleeping || (_aiState == PetAiState.Stretching && _stateElapsed < 1.0f))
                return CatExpression.Sleep;
            if (_blinkRemain > 0f) return CatExpression.Blink;
            return CatExpression.Idle;
        }

        private static float Clamp(float v, float lo, float hi)
        {
            if (v < lo) return lo;
            if (v > hi) return hi;
            return v;
        }

        public void Dispose()
        {
            if (Window != null && !Window.IsDisposed)
            {
                Window.Close();
                Window.Dispose();
            }
            if (Renderer != null)
            {
                Renderer.Dispose();
            }
        }
    }
}
