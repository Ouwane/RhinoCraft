using System;
using Rhino.Geometry;

namespace RhinoCraft
{
    internal sealed class PlayerInput
    {
        public double Forward;    // -1..1
        public double Strafe;     // -1..1 (right positive)
        public bool Jump;         // held
        public bool Sprint;
        public bool Sneak;
        public bool FlyToggle;    // double-tap space
        public bool Up, Down;     // flying
    }

    /// <summary>
    /// Minecraft-like character controller. All units are meters / seconds.
    /// Body = stack of spheres (pushes sideways), feet = multi-ray ground probe with step-up,
    /// so it can walk on Breps, Surfaces and Meshes, climb slopes up to 50° and stairs up to 0.6 m.
    /// </summary>
    internal sealed class Player
    {
        public const double Radius = 0.3;
        public const double Height = 1.8;
        public const double EyeHeight = 1.62;
        public const double SneakEyeHeight = 1.32;
        public const double StepHeight = 0.6;
        public const double Gravity = 30.0;
        public const double JumpVelocity = 8.6;     // ≈ 1.25 m jump
        public const double WalkSpeed = 4.317;
        public const double SprintSpeed = 5.612;
        public const double SneakSpeed = 1.31;
        public const double FlySpeed = 10.9;
        public const double FlySprintSpeed = 21.6;
        public const double StrideLength = 2.15;    // calm natural distance per footstep (~2 steps/sec walking)
        public static readonly double CosMaxSlope = Math.Cos(50.0 * Math.PI / 180.0);
        private static readonly double[] BodySphereHeights = { StepHeight + Radius, StepHeight + Radius * 2, Height - Radius };

        public Point3d Pos;            // feet
        public Vector3d Vel;
        public double Yaw;             // radians, 0 = +X
        public double Pitch;           // radians
        public bool OnGround;
        public bool Flying;
        public bool Sprinting;
        public bool Sneaking;
        public double CurrentEye = EyeHeight;
        public double EyeSmoothOffset;   // stair smoothing
        public HitKind GroundKind = HitKind.Ground;
        public int GroundBlockIndex = -1;
        public double DistanceWalked;
        public double WalkAmount;        // 0..1+ animation amplitude
        public double BodyYaw;           // smoothed yaw used for third-person body
        public double FallStartZ;

        // per-frame events
        public int StepsThisFrame;
        public double LandFallDistance = -1;
        public bool JumpedThisFrame;
        public bool StartedFlying, StoppedFlying;

        private double _stepAccum;

        public Vector3d Forward => new Vector3d(Math.Cos(Pitch) * Math.Cos(Yaw), Math.Cos(Pitch) * Math.Sin(Yaw), Math.Sin(Pitch));
        public Vector3d ForwardFlat => new Vector3d(Math.Cos(Yaw), Math.Sin(Yaw), 0);
        public Vector3d RightFlat => new Vector3d(Math.Sin(Yaw), -Math.Cos(Yaw), 0);
        public Point3d Eye => new Point3d(Pos.X, Pos.Y, Pos.Z + CurrentEye + EyeSmoothOffset);
        public double HorizontalSpeed => Math.Sqrt(Vel.X * Vel.X + Vel.Y * Vel.Y);

        public void Teleport(Point3d feet, double yaw)
        {
            Pos = feet;
            Vel = Vector3d.Zero;
            Yaw = yaw;
            BodyYaw = yaw;
            Pitch = 0;
            OnGround = false;
            Flying = false;
            EyeSmoothOffset = 0;
            FallStartZ = feet.Z;
        }

        public void Update(double dt, PlayerInput input, CollisionWorld world)
        {
            StepsThisFrame = 0;
            LandFallDistance = -1;
            JumpedThisFrame = false;
            StartedFlying = StoppedFlying = false;

            if (input.FlyToggle)
            {
                Flying = !Flying;
                if (Flying) { Vel.Z = 0; OnGround = false; StartedFlying = true; }
                else { StoppedFlying = true; FallStartZ = Pos.Z; }
            }

            int n = Math.Max(1, (int)Math.Ceiling(dt / (1.0 / 120.0)));
            double h = dt / n;
            for (int i = 0; i < n; i++) SubStep(h, input, world);

            // smoothing / animation
            EyeSmoothOffset *= Math.Exp(-dt * 14);
            if (Math.Abs(EyeSmoothOffset) < 1e-4) EyeSmoothOffset = 0;
            double targetEye = Sneaking ? SneakEyeHeight : EyeHeight;
            CurrentEye += (targetEye - CurrentEye) * (1 - Math.Exp(-dt * 16));

            double speed = HorizontalSpeed;
            double targetAmt = (OnGround && !Flying) ? Math.Min(1.3, speed / WalkSpeed) : 0;
            WalkAmount += (targetAmt - WalkAmount) * (1 - Math.Exp(-dt * 10));

            // body yaw follows movement direction (or camera when idle), like Minecraft
            double targetBody = Yaw;
            if (speed > 0.5)
            {
                double moveYaw = Math.Atan2(Vel.Y, Vel.X);
                double diff = WrapAngle(moveYaw - Yaw);
                if (Math.Abs(diff) < Math.PI * 0.6) targetBody = Yaw + diff * 0.5;
            }
            double bd = WrapAngle(targetBody - BodyYaw);
            if (Math.Abs(WrapAngle(Yaw - BodyYaw)) > 0.9) bd = WrapAngle(Yaw - BodyYaw); // head can't twist too far
            BodyYaw += bd * (1 - Math.Exp(-dt * 8));
        }

        public static double WrapAngle(double a)
        {
            while (a > Math.PI) a -= 2 * Math.PI;
            while (a < -Math.PI) a += 2 * Math.PI;
            return a;
        }

        private void SubStep(double h, PlayerInput inp, CollisionWorld w)
        {
            var f = ForwardFlat;
            var r = RightFlat;
            var wish = f * inp.Forward + r * inp.Strafe;
            if (wish.Length > 1) wish.Unitize();

            Sneaking = inp.Sneak && !Flying;
            if (inp.Sprint && inp.Forward > 0 && !Sneaking) Sprinting = true;
            if (inp.Forward <= 0 || Sneaking) Sprinting = false;

            double speed = Flying ? (Sprinting ? FlySprintSpeed : FlySpeed)
                         : Sneaking ? SneakSpeed
                         : Sprinting ? SprintSpeed : WalkSpeed;
            var target = wish * speed;
            double k = Flying ? 5.0 : (OnGround ? 16.0 : 2.4);
            var vh = new Vector3d(Vel.X, Vel.Y, 0);
            vh += (target - vh) * (1 - Math.Exp(-k * h));
            Vel.X = vh.X; Vel.Y = vh.Y;

            if (Flying)
            {
                double vz = 0;
                if (inp.Up) vz += 7.5;
                if (inp.Down) vz -= 7.5;
                Vel.Z += (vz - Vel.Z) * (1 - Math.Exp(-10 * h));
            }
            else
            {
                if (inp.Jump && OnGround)
                {
                    Vel.Z = JumpVelocity;
                    OnGround = false;
                    JumpedThisFrame = true;
                    FallStartZ = Pos.Z;
                    if (Sprinting) { Vel.X += f.X * 1.6; Vel.Y += f.Y * 1.6; } // sprint-jump boost
                }
                if (!OnGround)
                {
                    Vel.Z -= Gravity * h;
                    if (Vel.Z < -70) Vel.Z = -70;
                }
            }

            // ---------------- horizontal
            var move = new Vector3d(Vel.X * h, Vel.Y * h, 0);
            if (move.SquareLength > 1e-14)
            {
                MoveHorizontal(move, w);
                if (OnGround && !Flying)
                {
                    double dist = new Vector3d(move.X, move.Y, 0).Length;
                    DistanceWalked += dist;
                    _stepAccum += dist;
                    if (_stepAccum >= StrideLength)
                    {
                        _stepAccum -= StrideLength;
                        StepsThisFrame++;
                    }
                }
            }

            // ---------------- vertical
            if (Flying) MoveVerticalFree(h, w, true);
            else if (OnGround) FollowGround(w);
            else MoveVerticalFree(h, w, false);

            if (!OnGround && Pos.Z > FallStartZ) FallStartZ = Pos.Z;
            if (Flying) FallStartZ = Pos.Z;
        }

        private void MoveHorizontal(Vector3d move, CollisionWorld w)
        {
            if (Sneaking && OnGround)
            {
                // Minecraft sneak: never walk off an edge. Try full, then axis-separated.
                var old = Pos;
                TryMove(move, w);
                if (HasGround(w)) return;
                Pos = old;
                TryMove(new Vector3d(move.X, 0, 0), w);
                if (!HasGround(w)) { Pos = old; Vel.X = 0; }
                var mid = Pos;
                TryMove(new Vector3d(0, move.Y, 0), w);
                if (!HasGround(w)) { Pos = mid; Vel.Y = 0; }
                return;
            }
            TryMove(move, w);
        }

        private void TryMove(Vector3d move, CollisionWorld w)
        {
            // sub-divide so we never tunnel through thin walls
            double len = move.Length;
            int n = Math.Max(1, (int)Math.Ceiling(len / (Radius * 0.4)));
            var step = move / n;
            for (int i = 0; i < n; i++)
            {
                Pos += step;
                ResolveBody(w, !OnGround || Flying);
            }
        }

        private bool HasGround(CollisionWorld w) => FindGround(w, Pos, StepHeight, StepHeight, out _, out _, out _);

        private void ResolveBody(CollisionWorld w, bool includeFeet)
        {
            for (int iter = 0; iter < 3; iter++)
            {
                bool any = false;
                foreach (double hgt in BodySphereHeights)
                {
                    var c = new Point3d(Pos.X, Pos.Y, Pos.Z + hgt);
                    var push = w.SpherePush(ref c, Radius, true);
                    if (push.SquareLength > 1e-14)
                    {
                        Pos += push;
                        Slide(push);
                        any = true;
                    }
                }
                if (includeFeet)
                {
                    var c = new Point3d(Pos.X, Pos.Y, Pos.Z + Radius + 0.02);
                    var push = w.SpherePush(ref c, Radius, false);
                    if (push.SquareLength > 1e-14)
                    {
                        Pos += push;
                        Slide(push);
                        any = true;
                    }
                }
                if (!any) break;
            }
        }

        private void Slide(Vector3d push)
        {
            var nrm = push;
            if (!nrm.Unitize()) return;
            double vn = Vel * nrm;
            if (vn < 0) Vel -= nrm * vn;
        }

        private void FollowGround(CollisionWorld w)
        {
            if (FindGround(w, Pos, StepHeight, StepHeight, out double gz, out HitKind kind, out int blockIdx))
            {
                double dz = gz - Pos.Z;
                if (Math.Abs(dz) > 0.02)
                {
                    EyeSmoothOffset -= dz;   // camera glides up/down the stairs
                    EyeSmoothOffset = Math.Max(-StepHeight, Math.Min(StepHeight, EyeSmoothOffset));
                }
                Pos.Z = gz;
                Vel.Z = 0;
                GroundKind = kind;
                GroundBlockIndex = blockIdx;
            }
            else
            {
                OnGround = false;
                FallStartZ = Pos.Z;
            }
        }

        private void MoveVerticalFree(double h, CollisionWorld w, bool flying)
        {
            double dz = Vel.Z * h;
            if (dz > 0)
            {
                var head = new Point3d(Pos.X, Pos.Y, Pos.Z + Height - 0.1);
                if (w.Raycast(head, Vector3d.ZAxis, dz + 0.1, out RayHit hit))
                {
                    dz = Math.Max(0, hit.T - 0.1);
                    Vel.Z = 0;
                }
                Pos.Z += dz;
                if (flying) ResolveBody(w, true);
            }
            else
            {
                if (FindGround(w, Pos, 0.3, -dz + 1e-4, out double gz, out HitKind kind, out int bi) && gz >= Pos.Z + dz - 1e-6)
                {
                    double fall = FallStartZ - gz;
                    Pos.Z = gz;
                    Vel.Z = 0;
                    OnGround = true;
                    GroundKind = kind;
                    GroundBlockIndex = bi;
                    LandFallDistance = Math.Max(0, fall);
                    if (Flying) { Flying = false; StoppedFlying = true; LandFallDistance = 0; }
                }
                else
                {
                    Pos.Z += dz;
                    if (flying) ResolveBody(w, true);
                }
            }
        }

        private static readonly double[,] ProbeOffsets =
        {
            { 0, 0 }, { 0.8, 0 }, { -0.8, 0 }, { 0, 0.8 }, { 0, -0.8 },
            { 0.57, 0.57 }, { -0.57, 0.57 }, { 0.57, -0.57 }, { -0.57, -0.57 }
        };

        /// <summary>
        /// Multi-ray ground probe: returns the highest walkable surface between
        /// (feet + up) and (feet - down) within the player's footprint.
        /// </summary>
        public static bool FindGround(CollisionWorld w, Point3d feet, double up, double down, out double groundZ, out HitKind kind, out int blockIdx)
        {
            groundZ = double.NegativeInfinity;
            kind = HitKind.None;
            blockIdx = -1;
            bool found = false;
            int n = ProbeOffsets.GetLength(0);
            for (int i = 0; i < n; i++)
            {
                var o = new Point3d(feet.X + ProbeOffsets[i, 0] * Radius, feet.Y + ProbeOffsets[i, 1] * Radius, feet.Z + up);
                if (w.Raycast(o, -Vector3d.ZAxis, up + down, out RayHit hit))
                {
                    if (hit.Normal.Z < CosMaxSlope) continue;   // too steep
                    if (hit.Point.Z > groundZ)
                    {
                        groundZ = hit.Point.Z;
                        kind = hit.Kind;
                        blockIdx = hit.BlockIndex;
                        found = true;
                    }
                }
            }
            return found;
        }
    }
}
