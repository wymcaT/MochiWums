using System;
using System.Collections.Generic;
using System.Drawing;

namespace MochiCatPet
{
    public struct QuadCell
    {
        public int V00, V10, V11, V01;
        public float RestAreaA; // (V00, V10, V11)
        public float RestAreaB; // (V00, V11, V01)
        public float RestAreaC; // (V00, V10, V01)
        public float RestAreaD; // (V10, V11, V01)
    }

    public struct DistConstraint
    {
        public int A;
        public int B;
        public float RestLen;
        public float ComplianceScale; // 1.0 = structural, higher = softer
    }

    public struct LedgeSegment
    {
        public int Left;
        public int Right;
        public int Top;
        public IntPtr Hwnd;
    }

    public sealed class SoftBodyMesh
    {
        public const int GridCols = 12;
        public const int GridRows = 11;

        public int NodeCount;
        public float[] X;
        public float[] Y;
        public float[] PrevX;
        public float[] PrevY;
        public float[] Vx;
        public float[] Vy;
        public float[] RestX;      // Normalized around COM, scaled by current PetWidth
        public float[] RestY;
        public float[] BaseRestX;  // Unit-width normalized rest coords (width = 1.0)
        public float[] BaseRestY;
        public float[] U;
        public float[] V;
        public float[] Mass;
        public float[] InvMass;
        public float[] GrabWeight;
        public float[] GrabOffsetX;
        public float[] GrabOffsetY;

        public QuadCell[] Quads;
        public DistConstraint[] Constraints;

        public float PetWidth;
        public float PetHeight;
        public float AspectRatio;
        public bool IsFacingLeft { get; private set; }
        public int SoftnessPercent { get; private set; }

        // Derived state updated every frame
        public float ComX, ComY;
        public float ComVx, ComVy;
        public float RotationAngle; // radians, 0 = upright
        public float AngularVel;
        public float MinX, MinY, MaxX, MaxY;
        public float GroundY;
        public bool IsGrounded;
        public bool IsStackedOnCat;
        public int GroundedNodes;
        public float LastImpactSpeed;
        public float TotalDeformEnergy;
        public IntPtr StandingWindowHwnd;

        // Soft deformation modifiers (driven by AI / petting / melt)
        public float TargetSquashX = 1.0f;
        public float TargetSquashY = 1.0f;
        public float CurrentSquashX = 1.0f;
        public float CurrentSquashY = 1.0f;
        public float TurnSquashX = 1.0f;
        public float TargetTiltBias = 0.0f;
        public float MeltFactor = 0.0f; // 0 = normal, 1 = melted pancake

        // Grabbing state
        public bool IsGrabbed;
        public float GrabTargetX;
        public float GrabTargetY;
        public float GrabAnchorU;
        public float GrabAnchorV;
        public float GrabStretchAmount;

        // External temporary suppression of window ledge landing (e.g. when hopping off or pushed down)
        public float IgnoreLedgeTimer;

        private readonly PremulTexture _maskTex;
        private int _stepCounter;

        // Softness parameters (tuned for 6 substeps/frame so jelly visibly squishes, stretches, and jiggles!)
        private float _distRelCompliance = 7.5f;
        private float _areaRelCompliance = 0.35f;
        private float _shapeAlpha = 0.015f;
        private float _internalDamping = 0.988f;
        private float _bounceRestitution = 0.36f;

        public SoftBodyMesh(PremulTexture maskTex, float initialWidth, float startCenterX, float startBottomY)
        {
            _maskTex = maskTex;
            AspectRatio = (float)maskTex.Height / (float)maskTex.Width;
            BuildTopology(maskTex);
            SetSize(initialWidth, false);
            ResetPosition(startCenterX, startBottomY);
        }

        private void BuildTopology(PremulTexture tex)
        {
            int stride = GridCols + 1;
            int totalGrid = (GridCols + 1) * (GridRows + 1);
            bool[,] activeCell = new bool[GridCols, GridRows];

            for (int r = 0; r < GridRows; r++)
            {
                float v0 = (float)r / GridRows;
                float v1 = (float)(r + 1) / GridRows;
                for (int c = 0; c < GridCols; c++)
                {
                    float u0 = (float)c / GridCols;
                    float u1 = (float)(c + 1) / GridCols;
                    // Exact UV cell check (no extra padding) so the empty gap between ears stays unbridged!
                    activeCell[c, r] = HasOpaqueExact(tex, u0, v0, u1, v1, 16);
                }
            }

            // Keep only the largest 4-connected component of active cells
            bool[,] visited = new bool[GridCols, GridRows];
            List<Point> bestComp = new List<Point>();
            int[] dx4 = new int[] { 1, -1, 0, 0 };
            int[] dy4 = new int[] { 0, 0, 1, -1 };

            for (int r = 0; r < GridRows; r++)
            {
                for (int c = 0; c < GridCols; c++)
                {
                    if (!activeCell[c, r] || visited[c, r]) continue;
                    List<Point> comp = new List<Point>();
                    Queue<Point> q = new Queue<Point>();
                    visited[c, r] = true;
                    q.Enqueue(new Point(c, r));
                    while (q.Count > 0)
                    {
                        Point p = q.Dequeue();
                        comp.Add(p);
                        for (int k = 0; k < 4; k++)
                        {
                            int nc = p.X + dx4[k];
                            int nr = p.Y + dy4[k];
                            if (nc >= 0 && nc < GridCols && nr >= 0 && nr < GridRows &&
                                activeCell[nc, nr] && !visited[nc, nr])
                            {
                                visited[nc, nr] = true;
                                q.Enqueue(new Point(nc, nr));
                            }
                        }
                    }
                    if (comp.Count > bestComp.Count) bestComp = comp;
                }
            }

            bool[,] keepCell = new bool[GridCols, GridRows];
            for (int i = 0; i < bestComp.Count; i++)
            {
                keepCell[bestComp[i].X, bestComp[i].Y] = true;
            }

            int[] gridToNode = new int[totalGrid];
            for (int i = 0; i < totalGrid; i++) gridToNode[i] = -1;

            List<float> uList = new List<float>();
            List<float> vList = new List<float>();
            List<QuadCell> quadList = new List<QuadCell>();

            for (int r = 0; r < GridRows; r++)
            {
                for (int c = 0; c < GridCols; c++)
                {
                    if (!keepCell[c, r]) continue;
                    int i00 = GetOrCreateNode(c, r, stride, gridToNode, uList, vList);
                    int i10 = GetOrCreateNode(c + 1, r, stride, gridToNode, uList, vList);
                    int i11 = GetOrCreateNode(c + 1, r + 1, stride, gridToNode, uList, vList);
                    int i01 = GetOrCreateNode(c, r + 1, stride, gridToNode, uList, vList);

                    QuadCell qc = new QuadCell();
                    qc.V00 = i00;
                    qc.V10 = i10;
                    qc.V11 = i11;
                    qc.V01 = i01;
                    quadList.Add(qc);
                }
            }

            NodeCount = uList.Count;
            U = uList.ToArray();
            V = vList.ToArray();
            Quads = quadList.ToArray();

            X = new float[NodeCount];
            Y = new float[NodeCount];
            PrevX = new float[NodeCount];
            PrevY = new float[NodeCount];
            Vx = new float[NodeCount];
            Vy = new float[NodeCount];
            RestX = new float[NodeCount];
            RestY = new float[NodeCount];
            BaseRestX = new float[NodeCount];
            BaseRestY = new float[NodeCount];
            Mass = new float[NodeCount];
            InvMass = new float[NodeCount];
            GrabWeight = new float[NodeCount];
            GrabOffsetX = new float[NodeCount];
            GrabOffsetY = new float[NodeCount];

            // Compute mass distribution: lighter floppy ears, slightly heavier bottom belly (roly-poly effect!)
            float sumM = 0f, sumMx = 0f, sumMy = 0f;
            for (int i = 0; i < NodeCount; i++)
            {
                float m = 1.0f;
                if (V[i] < 0.25f) m = 0.74f;       // Ear tips: super floppy & bouncy
                else if (V[i] > 0.76f) m = 1.42f;  // Bottom belly: gentle roly-poly balance
                else if (V[i] > 0.62f) m = 1.18f;

                Mass[i] = m;
                InvMass[i] = 1.0f / m;

                float ux = U[i];
                float uy = V[i] * AspectRatio;
                sumM += m;
                sumMx += m * ux;
                sumMy += m * uy;
            }
            float restCx = sumMx / sumM;
            float restCy = sumMy / sumM;

            for (int i = 0; i < NodeCount; i++)
            {
                BaseRestX[i] = U[i] - restCx;
                BaseRestY[i] = V[i] * AspectRatio - restCy;
            }

            // Build structural, shear, and 2-hop bending constraints (deduplicated)
            HashSet<long> edgeSet = new HashSet<long>();
            List<DistConstraint> cons = new List<DistConstraint>();

            // Structural + Shear from every active quad
            for (int i = 0; i < Quads.Length; i++)
            {
                QuadCell q = Quads[i];
                AddEdge(edgeSet, cons, q.V00, q.V10, 1.0f);
                AddEdge(edgeSet, cons, q.V10, q.V11, 1.0f);
                AddEdge(edgeSet, cons, q.V11, q.V01, 1.0f);
                AddEdge(edgeSet, cons, q.V01, q.V00, 1.0f);
                // Shear diagonals
                AddEdge(edgeSet, cons, q.V00, q.V11, 1.35f);
                AddEdge(edgeSet, cons, q.V10, q.V01, 1.35f);
            }

            // 2-hop bending edges ONLY where both intervening cells exist (never across ear gap!)
            for (int r = 0; r <= GridRows; r++)
            {
                for (int c = 0; c <= GridCols - 2; c++)
                {
                    int n0 = gridToNode[r * stride + c];
                    int n1 = gridToNode[r * stride + (c + 1)];
                    int n2 = gridToNode[r * stride + (c + 2)];
                    if (n0 >= 0 && n1 >= 0 && n2 >= 0)
                    {
                        // Verify both segments are connected by active cells
                        bool seg1 = (r < GridRows && keepCell[c, r]) || (r > 0 && keepCell[c, r - 1]);
                        bool seg2 = (r < GridRows && keepCell[c + 1, r]) || (r > 0 && keepCell[c + 1, r - 1]);
                        if (seg1 && seg2)
                        {
                            AddEdge(edgeSet, cons, n0, n2, 3.2f);
                        }
                    }
                }
            }
            for (int c = 0; c <= GridCols; c++)
            {
                for (int r = 0; r <= GridRows - 2; r++)
                {
                    int n0 = gridToNode[r * stride + c];
                    int n1 = gridToNode[(r + 1) * stride + c];
                    int n2 = gridToNode[(r + 2) * stride + c];
                    if (n0 >= 0 && n1 >= 0 && n2 >= 0)
                    {
                        bool seg1 = (c < GridCols && keepCell[c, r]) || (c > 0 && keepCell[c - 1, r]);
                        bool seg2 = (c < GridCols && keepCell[c, r + 1]) || (c > 0 && keepCell[c - 1, r + 1]);
                        if (seg1 && seg2)
                        {
                            AddEdge(edgeSet, cons, n0, n2, 3.2f);
                        }
                    }
                }
            }

            Constraints = cons.ToArray();
        }

        private static bool HasOpaqueExact(PremulTexture tex, float u0, float v0, float u1, float v1, byte threshold)
        {
            int x0 = Math.Max(0, (int)Math.Floor(u0 * tex.Width));
            int y0 = Math.Max(0, (int)Math.Floor(v0 * tex.Height));
            int x1 = Math.Min(tex.Width - 1, (int)Math.Ceiling(u1 * tex.Width));
            int y1 = Math.Min(tex.Height - 1, (int)Math.Ceiling(v1 * tex.Height));
            for (int y = y0; y <= y1; y++)
            {
                int row = y * tex.Width;
                for (int x = x0; x <= x1; x++)
                {
                    if (tex.Alpha[row + x] >= threshold)
                        return true;
                }
            }
            return false;
        }

        private static int GetOrCreateNode(int c, int r, int stride, int[] gridToNode, List<float> uList, List<float> vList)
        {
            int gi = r * stride + c;
            int idx = gridToNode[gi];
            if (idx >= 0) return idx;
            idx = uList.Count;
            gridToNode[gi] = idx;
            uList.Add((float)c / GridCols);
            vList.Add((float)r / GridRows);
            return idx;
        }

        private static void AddEdge(HashSet<long> set, List<DistConstraint> list, int a, int b, float complianceScale)
        {
            int lo = a < b ? a : b;
            int hi = a < b ? b : a;
            long key = ((long)lo << 20) | (uint)hi;
            if (!set.Add(key)) return;
            DistConstraint dc = new DistConstraint();
            dc.A = lo;
            dc.B = hi;
            dc.ComplianceScale = complianceScale;
            list.Add(dc);
        }

        public void ApplySoftnessPreset(SoftnessPreset preset)
        {
            if (preset == SoftnessPreset.Pudding) ApplySoftnessPercent(85);
            else if (preset == SoftnessPreset.Jelly) ApplySoftnessPercent(20);
            else ApplySoftnessPercent(55);
        }

        public void ApplySoftnessPercent(int percent)
        {
            percent = PetSettings.ClampSoftness(percent);
            SoftnessPercent = percent;
            float t = percent / 100.0f;

            // Smooth perceptual curve from 0% (firm snappy gummy) -> 55% (balanced mochi) -> 100% (ultra-soft slime pudding)
            _distRelCompliance = 1.65f * (float)Math.Pow(17.5, t);
            _areaRelCompliance = 0.11f * (float)Math.Pow(6.8, t);
            _shapeAlpha = 0.042f * (float)Math.Pow(0.145, t);
            _internalDamping = 0.985f + 0.0062f * t;
            _bounceRestitution = 0.52f - 0.27f * t;
        }

        /// <summary>
        /// Mirrors the soft-body silhouette, rest geometry, quad winding (preserving positive signed areas),
        /// and particle offsets horizontally around the center of mass so asymmetric ears & face flip seamlessly!
        /// </summary>
        public void SetFacingLeft(bool facingLeft)
        {
            if (IsFacingLeft == facingLeft) return;
            IsFacingLeft = facingLeft;

            float cx = ComX;
            float prevCx = 0f, mSum = 0f;
            for (int i = 0; i < NodeCount; i++)
            {
                float m = Mass[i];
                mSum += m;
                prevCx += m * PrevX[i];
            }
            prevCx /= Math.Max(1e-4f, mSum);

            for (int i = 0; i < NodeCount; i++)
            {
                BaseRestX[i] = -BaseRestX[i];
                RestX[i] = -RestX[i];
                // Mirror particle offset around COM while keeping overall translational momentum ComVx intact!
                X[i] = cx - (X[i] - cx);
                PrevX[i] = prevCx - (PrevX[i] - prevCx);
                float relVx = Vx[i] - ComVx;
                Vx[i] = ComVx - relVx;
            }

            // Flip quad horizontal winding (V00 <-> V10, V01 <-> V11) so all 4 triangle RestAreas remain strictly positive!
            for (int qi = 0; qi < Quads.Length; qi++)
            {
                QuadCell q = Quads[qi];
                int t0 = q.V00; q.V00 = q.V10; q.V10 = t0;
                int t1 = q.V01; q.V01 = q.V11; q.V11 = t1;
                q.RestAreaA = SignedTriArea(RestX[q.V00], RestY[q.V00], RestX[q.V10], RestY[q.V10], RestX[q.V11], RestY[q.V11]);
                q.RestAreaB = SignedTriArea(RestX[q.V00], RestY[q.V00], RestX[q.V11], RestY[q.V11], RestX[q.V01], RestY[q.V01]);
                q.RestAreaC = SignedTriArea(RestX[q.V00], RestY[q.V00], RestX[q.V10], RestY[q.V10], RestX[q.V01], RestY[q.V01]);
                q.RestAreaD = SignedTriArea(RestX[q.V10], RestY[q.V10], RestX[q.V11], RestY[q.V11], RestX[q.V01], RestY[q.V01]);
                Quads[qi] = q;
            }

            RotationAngle = -RotationAngle;
            UpdateDerivedState();
        }

        public void SetSize(float newWidth, bool preservePosition)
        {
            float oldWidth = PetWidth > 1f ? PetWidth : newWidth;
            float cx = ComX;
            float bottom = MaxY;

            PetWidth = newWidth;
            PetHeight = newWidth * AspectRatio;

            for (int i = 0; i < NodeCount; i++)
            {
                RestX[i] = BaseRestX[i] * PetWidth;
                RestY[i] = BaseRestY[i] * PetWidth;
            }

            for (int i = 0; i < Constraints.Length; i++)
            {
                int a = Constraints[i].A;
                int b = Constraints[i].B;
                float dx = RestX[b] - RestX[a];
                float dy = RestY[b] - RestY[a];
                Constraints[i].RestLen = (float)Math.Sqrt(dx * dx + dy * dy);
            }

            for (int i = 0; i < Quads.Length; i++)
            {
                QuadCell q = Quads[i];
                q.RestAreaA = SignedTriArea(RestX[q.V00], RestY[q.V00], RestX[q.V10], RestY[q.V10], RestX[q.V11], RestY[q.V11]);
                q.RestAreaB = SignedTriArea(RestX[q.V00], RestY[q.V00], RestX[q.V11], RestY[q.V11], RestX[q.V01], RestY[q.V01]);
                q.RestAreaC = SignedTriArea(RestX[q.V00], RestY[q.V00], RestX[q.V10], RestY[q.V10], RestX[q.V01], RestY[q.V01]);
                q.RestAreaD = SignedTriArea(RestX[q.V10], RestY[q.V10], RestX[q.V11], RestY[q.V11], RestX[q.V01], RestY[q.V01]);
                Quads[i] = q;
            }

            if (preservePosition && oldWidth > 1f)
            {
                float ratio = newWidth / oldWidth;
                for (int i = 0; i < NodeCount; i++)
                {
                    X[i] = cx + (X[i] - cx) * ratio;
                    Y[i] = bottom + (Y[i] - bottom) * ratio;
                    PrevX[i] = X[i];
                    PrevY[i] = Y[i];
                }
                UpdateDerivedState();
            }
        }

        public void ResetPosition(float centerX, float bottomY)
        {
            float maxRestY = 0f;
            for (int i = 0; i < NodeCount; i++)
            {
                if (RestY[i] > maxRestY) maxRestY = RestY[i];
            }
            float cy = bottomY - maxRestY;
            for (int i = 0; i < NodeCount; i++)
            {
                X[i] = centerX + RestX[i];
                Y[i] = cy + RestY[i];
                PrevX[i] = X[i];
                PrevY[i] = Y[i];
                Vx[i] = 0f;
                Vy[i] = 0f;
            }
            IsGrabbed = false;
            RotationAngle = 0f;
            AngularVel = 0f;
            UpdateDerivedState();
        }

        public bool HitTestScreenPoint(float sx, float sy, float extraPadding, out float hitU, out float hitV)
        {
            hitU = 0.5f;
            hitV = 0.5f;
            if (sx < MinX - extraPadding || sx > MaxX + extraPadding ||
                sy < MinY - extraPadding || sy > MaxY + extraPadding)
            {
                return false;
            }

            // First pass: exact triangle hit + alpha check
            for (int i = 0; i < Quads.Length; i++)
            {
                QuadCell q = Quads[i];
                float u, v;
                if (PointInTriUv(sx, sy, q.V00, q.V10, q.V11, out u, out v) ||
                    PointInTriUv(sx, sy, q.V00, q.V11, q.V01, out u, out v))
                {
                    if (_maskTex.SampleAlpha(u, v) >= 28)
                    {
                        hitU = u;
                        hitV = v;
                        return true;
                    }
                }
            }

            if (extraPadding > 0.5f)
            {
                // Soft border margin so grabbing thin ear tips feels effortless
                float bestD2 = extraPadding * extraPadding;
                int bestNode = -1;
                for (int i = 0; i < NodeCount; i++)
                {
                    float dx = sx - X[i];
                    float dy = sy - Y[i];
                    float d2 = dx * dx + dy * dy;
                    if (d2 < bestD2)
                    {
                        bestD2 = d2;
                        bestNode = i;
                    }
                }
                if (bestNode >= 0)
                {
                    hitU = U[bestNode];
                    hitV = V[bestNode];
                    return true;
                }
            }
            return false;
        }

        private bool PointInTriUv(float px, float py, int i0, int i1, int i2, out float u, out float v)
        {
            float x0 = X[i0], y0 = Y[i0];
            float x1 = X[i1], y1 = Y[i1];
            float x2 = X[i2], y2 = Y[i2];

            float denom = (y1 - y2) * (x0 - x2) + (x2 - x1) * (y0 - y2);
            if (Math.Abs(denom) < 1e-5f)
            {
                u = 0f; v = 0f;
                return false;
            }
            float w0 = ((y1 - y2) * (px - x2) + (x2 - x1) * (py - y2)) / denom;
            float w1 = ((y2 - y0) * (px - x2) + (x0 - x2) * (py - y2)) / denom;
            float w2 = 1.0f - w0 - w1;

            if (w0 >= -0.02f && w1 >= -0.02f && w2 >= -0.02f)
            {
                u = w0 * U[i0] + w1 * U[i1] + w2 * U[i2];
                v = w0 * V[i0] + w1 * V[i1] + w2 * V[i2];
                return true;
            }
            u = 0f; v = 0f;
            return false;
        }

        public bool MapUvToWorld(float targetU, float targetV, out float wx, out float wy)
        {
            for (int i = 0; i < Quads.Length; i++)
            {
                QuadCell q = Quads[i];
                float u0 = U[q.V00], v0 = V[q.V00];
                float u1 = U[q.V11], v1 = V[q.V11];
                float uMin = u0 < u1 ? u0 : u1;
                float uMax = u0 > u1 ? u0 : u1;
                float vMin = v0 < v1 ? v0 : v1;
                float vMax = v0 > v1 ? v0 : v1;
                if (targetU >= uMin - 0.001f && targetU <= uMax + 0.001f &&
                    targetV >= vMin - 0.001f && targetV <= vMax + 0.001f)
                {
                    float du = u1 - u0;
                    float dv = v1 - v0;
                    float tx = (Math.Abs(du) > 1e-5f) ? (targetU - u0) / du : 0f;
                    float ty = (Math.Abs(dv) > 1e-5f) ? (targetV - v0) / dv : 0f;
                    if (tx < 0f) tx = 0f; else if (tx > 1f) tx = 1f;
                    if (ty < 0f) ty = 0f; else if (ty > 1f) ty = 1f;
                    float a = (1f - tx) * (1f - ty);
                    float b = tx * (1f - ty);
                    float c = tx * ty;
                    float d = (1f - tx) * ty;
                    wx = a * X[q.V00] + b * X[q.V10] + c * X[q.V11] + d * X[q.V01];
                    wy = a * Y[q.V00] + b * Y[q.V10] + c * Y[q.V11] + d * Y[q.V01];
                    return true;
                }
            }
            wx = ComX;
            wy = ComY;
            return false;
        }

        public void BeginGrab(float screenX, float screenY, float hitU, float hitV)
        {
            IsGrabbed = true;
            GrabTargetX = screenX;
            GrabTargetY = screenY;
            GrabAnchorU = hitU;
            GrabAnchorV = hitV;
            StandingWindowHwnd = IntPtr.Zero;

            // Compute localized plump pinch patch so grabbing an ear stretches that ear softly
            // while the whole body hangs down, elongates & swings like squishy mochi!
            float sigma = PetWidth * 0.165f;
            float inv2Sig2 = 1.0f / (2.0f * sigma * sigma);
            float maxW = 0f;

            for (int i = 0; i < NodeCount; i++)
            {
                float dx = X[i] - screenX;
                float dy = Y[i] - screenY;
                float d2 = dx * dx + dy * dy;
                float w = (float)Math.Exp(-d2 * inv2Sig2);
                if (w < 0.08f) w = 0f;
                GrabWeight[i] = w;
                GrabOffsetX[i] = dx * 0.56f; // gentle plump pinch like fingers holding soft mochi!
                GrabOffsetY[i] = dy * 0.56f;
                if (w > maxW) maxW = w;
            }

            // Guarantee at least nearest node has strong weight
            if (maxW < 0.5f)
            {
                int nearest = 0;
                float bestD2 = float.MaxValue;
                for (int i = 0; i < NodeCount; i++)
                {
                    float dx = X[i] - screenX;
                    float dy = Y[i] - screenY;
                    float d2 = dx * dx + dy * dy;
                    if (d2 < bestD2) { bestD2 = d2; nearest = i; }
                }
                GrabWeight[nearest] = 1.0f;
                GrabOffsetX[nearest] = 0f;
                GrabOffsetY[nearest] = 0f;
            }
        }

        public void UpdateGrabTarget(float screenX, float screenY)
        {
            GrabTargetX = screenX;
            GrabTargetY = screenY;
        }

        public void EndGrab(float throwVx, float throwVy)
        {
            IsGrabbed = false;
            // Generous high-energy throw cap so fast flicks really launch across a 2560px+ screen!
            float maxThrow = PetWidth * 38.0f;
            float speed = (float)Math.Sqrt(throwVx * throwVx + throwVy * throwVy);
            if (speed > maxThrow && speed > 1f)
            {
                float s = maxThrow / speed;
                throwVx *= s;
                throwVy *= s;
            }

            // Impart 100% full kinetic energy to the entire soft body (with slight whip lead near grabbed patch!)
            for (int i = 0; i < NodeCount; i++)
            {
                float whip = 0.96f + 0.14f * GrabWeight[i];
                Vx[i] = throwVx * whip;
                Vy[i] = throwVy * whip;
                GrabWeight[i] = 0f;
            }
            GrabStretchAmount = 0f;
        }

        public void ApplyInPlaceRipple(float screenX, float screenY, float impulseX, float impulseY, float radiusFactor)
        {
            // Zero-net-momentum local jelly dent/ripple: jiggles & wobbles vividly WITHOUT pushing the wum away!
            float radius = PetWidth * radiusFactor;
            float inv2R2 = 1.0f / (2.0f * radius * radius);
            float sumM = 0f, sumMx = 0f, sumMy = 0f;
            float[] dvx = new float[NodeCount];
            float[] dvy = new float[NodeCount];

            for (int i = 0; i < NodeCount; i++)
            {
                float dx = X[i] - screenX;
                float dy = Y[i] - screenY;
                float d2 = dx * dx + dy * dy;
                float w = (float)Math.Exp(-d2 * inv2R2);
                if (w > 0.015f)
                {
                    dvx[i] = impulseX * w * InvMass[i];
                    dvy[i] = impulseY * w * InvMass[i];
                }
                float m = Mass[i];
                sumM += m;
                sumMx += m * dvx[i];
                sumMy += m * dvy[i];
            }

            float avgVx = sumMx / Math.Max(1e-4f, sumM);
            float avgVy = sumMy / Math.Max(1e-4f, sumM);
            for (int i = 0; i < NodeCount; i++)
            {
                Vx[i] += (dvx[i] - avgVx);
                Vy[i] += (dvy[i] - avgVy);
            }
        }

        public void ApplyEarWiggle(float strength, float phaseSign)
        {
            // Independently flicks left & right ears + subtle top-head jelly shimmy!
            for (int i = 0; i < NodeCount; i++)
            {
                if (V[i] < 0.30f)
                {
                    float side = (U[i] < 0.5f) ? -1f : 1f;
                    float earFactor = (0.30f - V[i]) / 0.30f;
                    Vx[i] += phaseSign * side * strength * earFactor * InvMass[i];
                    Vy[i] -= Math.Abs(phaseSign) * strength * 0.25f * earFactor * InvMass[i];
                }
            }
        }

        public void ApplyShearShimmy(float strength)
        {
            // Playful horizontal jelly shear wave (top goes one way, bottom counters so it stays in place!)
            for (int i = 0; i < NodeCount; i++)
            {
                float verticalOffset = 0.52f - V[i];
                Vx[i] += verticalOffset * strength * InvMass[i];
            }
        }

        public void ApplyPokeImpulse(float screenX, float screenY, float impulseX, float impulseY, float radiusFactor)
        {
            float radius = PetWidth * radiusFactor;
            float inv2R2 = 1.0f / (2.0f * radius * radius);
            for (int i = 0; i < NodeCount; i++)
            {
                float dx = X[i] - screenX;
                float dy = Y[i] - screenY;
                float d2 = dx * dx + dy * dy;
                float w = (float)Math.Exp(-d2 * inv2R2);
                if (w > 0.02f)
                {
                    // Local directional push + radial dimple dent!
                    float dist = (float)Math.Sqrt(d2) + 1f;
                    float radial = (w * 0.25f) * (PetWidth * 1.4f);
                    Vx[i] += (impulseX * w + (dx / dist) * radial * 0.25f) * InvMass[i];
                    Vy[i] += (impulseY * w + (dy / dist) * radial * 0.25f) * InvMass[i];
                }
            }
        }

        public void ApplyPetBrush(float screenX, float screenY, float moveDx, float moveDy, float dt)
        {
            // Soft petting squish in place: zero net horizontal push so the wum never slides away while petted!
            float radius = PetWidth * 0.36f;
            float inv2R2 = 1.0f / (2.0f * radius * radius);
            float scale = PetWidth / 160f;
            float sumM = 0f, sumMx = 0f;
            float[] dvx = new float[NodeCount];

            for (int i = 0; i < NodeCount; i++)
            {
                float dx = X[i] - screenX;
                float dy = Y[i] - screenY;
                float d2 = dx * dx + dy * dy;
                float w = (float)Math.Exp(-d2 * inv2R2);
                if (w > 0.03f)
                {
                    dvx[i] = Math.Max(-140f * scale, Math.Min(140f * scale, moveDx * 3.8f)) * w * InvMass[i];
                    Vy[i] += (230f * scale * dt + Math.Max(-90f * scale, Math.Min(120f * scale, moveDy * 2.0f))) * w * InvMass[i];
                }
                sumM += Mass[i];
                sumMx += Mass[i] * dvx[i];
            }
            float avgVx = sumMx / Math.Max(1e-4f, sumM);
            for (int i = 0; i < NodeCount; i++)
            {
                Vx[i] += (dvx[i] - avgVx);
            }
        }

        public void ApplyWholeBodyImpulse(float vx, float vy, float angularImpulse)
        {
            for (int i = 0; i < NodeCount; i++)
            {
                float rx = X[i] - ComX;
                float ry = Y[i] - ComY;
                Vx[i] += vx - angularImpulse * ry;
                Vy[i] += vy + angularImpulse * rx;
            }
        }

        public void ApplyHopLaunch(float vx, float vy)
        {
            StandingWindowHwnd = IntPtr.Zero;
            // Launch top slightly faster than bottom for super cute stretch-on-takeoff!
            for (int i = 0; i < NodeCount; i++)
            {
                float topBoost = 1.0f + (0.5f - V[i]) * 0.26f;
                Vx[i] = vx * (0.9f + 0.2f * (1f - V[i]));
                Vy[i] = vy * topBoost;
            }
        }

        public void ApplySquishWave(float strength)
        {
            // Fun celebratory vertical bounce-wobble
            for (int i = 0; i < NodeCount; i++)
            {
                float rx = X[i] - ComX;
                float ry = Y[i] - ComY;
                Vx[i] += (rx / (PetWidth * 0.5f)) * strength * 0.55f;
                Vy[i] -= (ry / (PetHeight * 0.5f)) * strength * 0.75f;
            }
        }

        public void Step(float dt, Rectangle bounds, List<LedgeSegment> ledges, bool enableLedges, float timeSec)
        {
            Step(dt, new Rectangle[] { bounds }, ledges, enableLedges, timeSec);
        }

        public void Step(float dt, Rectangle[] workAreas, List<LedgeSegment> ledges, bool enableLedges, float timeSec)
        {
            if (dt <= 0f) return;
            if (dt > 0.025f) dt = 0.025f;
            if (workAreas == null || workAreas.Length == 0) return;

            if (IgnoreLedgeTimer > 0f)
            {
                IgnoreLedgeTimer -= dt;
                if (IgnoreLedgeTimer < 0f) IgnoreLedgeTimer = 0f;
            }

            // Smoothly interpolate target squash/stretch
            float sqRate = Math.Min(1f, dt * 11f);
            CurrentSquashX += (TargetSquashX - CurrentSquashX) * sqRate;
            CurrentSquashY += (TargetSquashY - CurrentSquashY) * sqRate;

            const int subSteps = 6;
            float sdt = dt / subSteps;
            float sizeScale = PetWidth / 160.0f;
            float gravity = (IsGrabbed ? 2450f : 1580f) * sizeScale;

            // Gentle idle breathing ripple when resting (+ smooth horizontal turn squeeze!)
            float breathWave = (float)Math.Sin(timeSec * 2.4f);
            float effSquashX = CurrentSquashX * TurnSquashX * (1f + 0.022f * breathWave) * (1f + 0.28f * MeltFactor);
            float effSquashY = CurrentSquashY * (1f - 0.024f * breathWave) * (1f - 0.35f * MeltFactor);

            LastImpactSpeed = 0f;
            GroundedNodes = 0;
            IntPtr hitLedgeHwnd = IntPtr.Zero;

            // Adjust softness dynamically when grabbed (extra stretchy & soft!) or melted
            float refSdt = 1.0f / 360.0f;
            float dtRatio2 = (refSdt / sdt) * (refSdt / sdt);
            float grabSoftMul = IsGrabbed ? 2.1f : (1.0f + MeltFactor * 1.8f);
            float distAlpha = _distRelCompliance * grabSoftMul * dtRatio2;
            float cellSpan = PetWidth / (float)GridCols;
            float areaAlpha = _areaRelCompliance * (cellSpan * cellSpan) * (IsGrabbed ? 1.15f : 1.0f) * dtRatio2;
            float areaTargetScale = effSquashX * effSquashY;
            float shapeStiff = _shapeAlpha * (IsGrabbed ? 0.30f : (1.0f - MeltFactor * 0.45f));

            // Pre-check previous bottom to detect crossing a window ledge from above
            float prevMinY = MinY;

            for (int s = 0; s < subSteps; s++)
            {
                _stepCounter++;

                // 1. Predict positions with gravity & soft grab spring
                for (int i = 0; i < NodeCount; i++)
                {
                    PrevX[i] = X[i];
                    PrevY[i] = Y[i];

                    Vy[i] += gravity * sdt;

                    if (IsGrabbed && GrabWeight[i] > 0f)
                    {
                        float tx = GrabTargetX + GrabOffsetX[i];
                        float ty = GrabTargetY + GrabOffsetY[i];
                        float w = GrabWeight[i];
                        // Critically damped soft mochi grab spring
                        float k = 520f * w;
                        float c = 28f * w;
                        Vx[i] += ((tx - X[i]) * k - Vx[i] * c) * sdt;
                        Vy[i] += ((ty - Y[i]) * k - Vy[i] * c) * sdt;
                    }

                    // Velocity safety clamp (generous headroom for high-speed yeets!)
                    float maxV = PetWidth * 46f;
                    if (Vx[i] > maxV) Vx[i] = maxV; else if (Vx[i] < -maxV) Vx[i] = -maxV;
                    if (Vy[i] > maxV) Vy[i] = maxV; else if (Vy[i] < -maxV) Vy[i] = -maxV;

                    X[i] += Vx[i] * sdt;
                    Y[i] += Vy[i] * sdt;

                    // Soft direct positional follow for the exact grabbed core so lifting feels responsive yet soft
                    if (IsGrabbed && GrabWeight[i] > 0.35f)
                    {
                        float tx = GrabTargetX + GrabOffsetX[i];
                        float ty = GrabTargetY + GrabOffsetY[i];
                        float pull = (GrabWeight[i] - 0.35f) * 0.55f;
                        X[i] += (tx - X[i]) * pull;
                        Y[i] += (ty - Y[i]) * pull;
                    }
                }

                // 2. XPBD Distance constraints (1 clean Gauss-Seidel pass per substep = 6 passes/frame, super squishy & smooth!)
                for (int ci = 0; ci < Constraints.Length; ci++)
                {
                    int a = Constraints[ci].A;
                    int b = Constraints[ci].B;
                    float dx = X[b] - X[a];
                    float dy = Y[b] - Y[a];
                    float d2 = dx * dx + dy * dy;
                    if (d2 < 1e-6f) continue;
                    float d = (float)Math.Sqrt(d2);
                    float rest = Constraints[ci].RestLen;
                    float C = d - rest;
                    float wa = InvMass[a];
                    float wb = InvMass[b];
                    float alpha = distAlpha * Constraints[ci].ComplianceScale;
                    float wSum = wa + wb + alpha;
                    if (wSum < 1e-8f) continue;
                    float lambda = -C / wSum;
                    float nx = dx / d;
                    float ny = dy / d;
                    X[a] -= wa * lambda * nx;
                    Y[a] -= wa * lambda * ny;
                    X[b] += wb * lambda * nx;
                    Y[b] += wb * lambda * ny;
                }

                // 3. XPBD Incompressible Triangle Area Preservation + Anti-Inversion!
                bool altDiag = (_stepCounter & 1) == 1;
                for (int qi = 0; qi < Quads.Length; qi++)
                {
                    QuadCell q = Quads[qi];
                    if (!altDiag)
                    {
                        SolveAreaConstraint(q.V00, q.V10, q.V11, q.RestAreaA * areaTargetScale, areaAlpha);
                        SolveAreaConstraint(q.V00, q.V11, q.V01, q.RestAreaB * areaTargetScale, areaAlpha);
                    }
                    else
                    {
                        SolveAreaConstraint(q.V00, q.V10, q.V01, q.RestAreaC * areaTargetScale, areaAlpha);
                        SolveAreaConstraint(q.V10, q.V11, q.V01, q.RestAreaD * areaTargetScale, areaAlpha);
                    }
                }

                // 4. Corotated 2D Shape Matching (preserves adorable cat silhouette & allows full free rotation!)
                SolveShapeMatching(shapeStiff, effSquashX, effSquashY);

                // 5. Max stretch safety leash (prevents tearing even at insane mouse whip speeds)
                if (IsGrabbed)
                {
                    float maxLeash = PetWidth * 1.65f;
                    float maxLeash2 = maxLeash * maxLeash;
                    for (int i = 0; i < NodeCount; i++)
                    {
                        float dx = X[i] - GrabTargetX;
                        float dy = Y[i] - GrabTargetY;
                        float d2 = dx * dx + dy * dy;
                        if (d2 > maxLeash2)
                        {
                            float d = (float)Math.Sqrt(d2);
                            float sRatio = maxLeash / d;
                            X[i] = GrabTargetX + dx * sRatio;
                            Y[i] = GrabTargetY + dy * sRatio;
                        }
                    }
                }

                // 6. Multi-monitor collisions (union of all monitors' working areas: seams are 100% open passages!)
                int subGrounded = 0;
                int grabMonIdx = -1;
                if (IsGrabbed)
                {
                    for (int m = 0; m < workAreas.Length; m++)
                    {
                        Rectangle mr = workAreas[m];
                        if (GrabTargetX >= mr.Left && GrabTargetX <= mr.Right &&
                            GrabTargetY >= mr.Top && GrabTargetY <= mr.Bottom)
                        {
                            grabMonIdx = m;
                            break;
                        }
                    }
                }

                for (int i = 0; i < NodeCount; i++)
                {
                    float nvx = (X[i] - PrevX[i]) / sdt;
                    float nvy = (Y[i] - PrevY[i]) / sdt;

                    // Check if particle is freely inside ANY monitor's working area
                    bool insideAny = false;
                    for (int m = 0; m < workAreas.Length; m++)
                    {
                        Rectangle mr = workAreas[m];
                        if (X[i] >= mr.Left && X[i] <= mr.Right && Y[i] >= mr.Top && Y[i] <= mr.Bottom)
                        {
                            insideAny = true;
                            break;
                        }
                    }

                    bool hitFloor = false;
                    if (!insideAny)
                    {
                        // Clamp to nearest point on the union of all monitors' working areas
                        float bestCx = X[i];
                        float bestCy = Y[i];
                        float bestScore = float.MaxValue;

                        for (int m = 0; m < workAreas.Length; m++)
                        {
                            Rectangle mr = workAreas[m];
                            float clampX = X[i] < mr.Left ? mr.Left : (X[i] > mr.Right ? mr.Right : X[i]);
                            float clampY = Y[i] < mr.Top ? mr.Top : (Y[i] > mr.Bottom ? mr.Bottom : Y[i]);
                            float ddx = X[i] - clampX;
                            float ddy = Y[i] - clampY;
                            float d2 = ddx * ddx + ddy * ddy;
                            // Slight bias toward the monitor the grab cursor is currently on so trailing nodes glide smoothly over height steps!
                            float score = (m == grabMonIdx) ? (d2 * 0.45f) : d2;
                            if (score < bestScore)
                            {
                                bestScore = score;
                                bestCx = clampX;
                                bestCy = clampY;
                            }
                        }

                        float ox = X[i] - bestCx;
                        float oy = Y[i] - bestCy;
                        X[i] = bestCx;
                        Y[i] = bestCy;

                        // Determine whether this boundary push was a floor, ceiling, or outer side wall
                        if (oy > 0f && Math.Abs(oy) >= Math.Abs(ox))
                        {
                            // Floor (Taskbar top edge of whichever monitor this node is on)
                            hitFloor = true;
                            subGrounded++;
                            if (nvy > 0f)
                            {
                                if (nvy > LastImpactSpeed) LastImpactSpeed = nvy;
                                float bounce = 0.0f;
                                if (!IsGrabbed)
                                {
                                    if (nvy > 850f * sizeScale) bounce = Math.Min(0.60f, _bounceRestitution + 0.18f);
                                    else if (nvy > 280f * sizeScale) bounce = _bounceRestitution;
                                }
                                PrevY[i] = Y[i] + nvy * bounce * sdt;
                                float fric = IsGrabbed ? 0.55f : (Math.Abs(nvx) > 700f * sizeScale ? 0.93f : 0.84f);
                                PrevX[i] = X[i] - nvx * fric * sdt;
                            }
                        }
                        else if (oy < 0f && Math.Abs(oy) >= Math.Abs(ox))
                        {
                            // Ceiling of this monitor
                            if (nvy < 0f)
                            {
                                float imp = -nvy;
                                if (imp > LastImpactSpeed) LastImpactSpeed = imp;
                                float ceilBounce = (imp > 750f * sizeScale) ? Math.Min(0.62f, _bounceRestitution + 0.20f) : _bounceRestitution;
                                PrevY[i] = Y[i] + nvy * ceilBounce * sdt;
                            }
                        }
                        else if (Math.Abs(ox) > 0f)
                        {
                            // Outer left/right wall (or step wall outside an adjacent shorter monitor)
                            if ((ox < 0f && nvx < 0f) || (ox > 0f && nvx > 0f))
                            {
                                float imp = Math.Abs(nvx);
                                if (imp > LastImpactSpeed) LastImpactSpeed = imp;
                                float wallBounce = (imp > 750f * sizeScale) ? Math.Min(0.68f, _bounceRestitution + 0.24f) : _bounceRestitution;
                                PrevX[i] = X[i] + nvx * wallBounce * sdt;
                                PrevY[i] = Y[i] - nvy * 0.90f * sdt;
                            }
                        }
                    }

                    if (!hitFloor && enableLedges && !IsGrabbed && IgnoreLedgeTimer <= 0f && ledges != null && ledges.Count > 0)
                    {
                        // One-way platform landing on visible top-level window titlebars
                        if (nvy >= -40f * sizeScale)
                        {
                            float pyPrev = PrevY[i];
                            for (int li = 0; li < ledges.Count; li++)
                            {
                                LedgeSegment seg = ledges[li];
                                if (X[i] >= seg.Left + 8f && X[i] <= seg.Right - 8f)
                                {
                                    bool wasAbove = pyPrev <= seg.Top + 14f * sizeScale;
                                    bool nowAtOrBelow = Y[i] >= seg.Top && Y[i] <= seg.Top + 26f * sizeScale;
                                    if (wasAbove && nowAtOrBelow && prevMinY < seg.Top)
                                    {
                                        Y[i] = seg.Top;
                                        subGrounded++;
                                        hitLedgeHwnd = seg.Hwnd;
                                        if (nvy > LastImpactSpeed) LastImpactSpeed = nvy;
                                        float bounce = (nvy > 320f * sizeScale) ? (_bounceRestitution * 0.7f) : 0.0f;
                                        PrevY[i] = Y[i] + nvy * bounce * sdt;
                                        PrevX[i] = X[i] - nvx * 0.82f * sdt;
                                        break;
                                    }
                                }
                            }
                        }
                    }
                }

                if (subGrounded > GroundedNodes) GroundedNodes = subGrounded;

                // 7. Derive velocities + separate Rigid vs Internal Jelly Damping!
                float mSum = 0f, cx = 0f, cy = 0f, vcx = 0f, vcy = 0f;
                for (int i = 0; i < NodeCount; i++)
                {
                    Vx[i] = (X[i] - PrevX[i]) / sdt;
                    Vy[i] = (Y[i] - PrevY[i]) / sdt;
                    float m = Mass[i];
                    mSum += m;
                    cx += m * X[i];
                    cy += m * Y[i];
                    vcx += m * Vx[i];
                    vcy += m * Vy[i];
                }
                cx /= mSum; cy /= mSum;
                vcx /= mSum; vcy /= mSum;

                float angMom = 0f, inertia = 0f;
                for (int i = 0; i < NodeCount; i++)
                {
                    float rx = X[i] - cx;
                    float ry = Y[i] - cy;
                    float rvx = Vx[i] - vcx;
                    float rvy = Vy[i] - vcy;
                    float m = Mass[i];
                    angMom += m * (rx * rvy - ry * rvx);
                    inertia += m * (rx * rx + ry * ry);
                }
                float omega = angMom / (inertia + 1e-3f);

                float airDrag = IsGrabbed ? 0.992f : 0.9985f;
                float spinDrag = IsGrounded ? 0.965f : 0.993f;
                float intDamp = _internalDamping;

                for (int i = 0; i < NodeCount; i++)
                {
                    float rx = X[i] - cx;
                    float ry = Y[i] - cy;
                    float rvx = vcx - omega * ry;
                    float rvy = vcy + omega * rx;
                    float ivx = Vx[i] - rvx;
                    float ivy = Vy[i] - rvy;

                    // Slight extra spin damping to avoid chaotic spinning forever
                    float dampedOmega = omega * spinDrag;
                    float rigidVx = vcx * airDrag - dampedOmega * ry;
                    float rigidVy = vcy * airDrag + dampedOmega * rx;

                    Vx[i] = rigidVx + ivx * intDamp;
                    Vy[i] = rigidVy + ivy * intDamp;
                }
            }

            IsGrounded = (GroundedNodes >= 2) || IsStackedOnCat;
            IsStackedOnCat = false; // Refreshed each frame by ResolveCatCollision
            StandingWindowHwnd = (GroundedNodes >= 2) ? hitLedgeHwnd : IntPtr.Zero;
            UpdateDerivedState();

            // Estimate stretch ratio while grabbed (for cute reactions / sounds)
            if (IsGrabbed)
            {
                float span = Math.Max(MaxX - MinX, MaxY - MinY);
                float baseSpan = Math.Max(PetWidth, PetHeight);
                GrabStretchAmount = Math.Max(0f, (span / baseSpan) - 1.0f);
            }
            else
            {
                GrabStretchAmount = 0f;
            }
        }

        private void SolveAreaConstraint(int i0, int i1, int i2, float restArea, float alpha)
        {
            float x0 = X[i0], y0 = Y[i0];
            float x1 = X[i1], y1 = Y[i1];
            float x2 = X[i2], y2 = Y[i2];

            float area = SignedTriArea(x0, y0, x1, y1, x2, y2);
            float C = area - restArea;

            // Gradients of signed area A = 0.5*((x1-x0)*(y2-y0) - (y1-y0)*(x2-x0))
            float gx0 = 0.5f * (y1 - y2);
            float gy0 = 0.5f * (x2 - x1);
            float gx1 = 0.5f * (y2 - y0);
            float gy1 = 0.5f * (x0 - x2);
            float gx2 = 0.5f * (y0 - y1);
            float gy2 = 0.5f * (x1 - x0);

            float w0 = InvMass[i0];
            float w1 = InvMass[i1];
            float w2 = InvMass[i2];

            float denom =
                w0 * (gx0 * gx0 + gy0 * gy0) +
                w1 * (gx1 * gx1 + gy1 * gy1) +
                w2 * (gx2 * gx2 + gy2 * gy2);

            // Hard anti-inversion safeguard if cell collapses near zero or negative area
            float effAlpha = (area < restArea * 0.35f) ? (alpha * 0.04f) : alpha;
            denom += effAlpha;
            if (denom < 1e-6f) return;

            float lambda = -C / denom;
            X[i0] += w0 * lambda * gx0;
            Y[i0] += w0 * lambda * gy0;
            X[i1] += w1 * lambda * gx1;
            Y[i1] += w1 * lambda * gy1;
            X[i2] += w2 * lambda * gx2;
            Y[i2] += w2 * lambda * gy2;
        }

        private void SolveShapeMatching(float alpha, float squashX, float squashY)
        {
            float mSum = 0f, cx = 0f, cy = 0f;
            for (int i = 0; i < NodeCount; i++)
            {
                float m = Mass[i];
                mSum += m;
                cx += m * X[i];
                cy += m * Y[i];
            }
            cx /= mSum;
            cy /= mSum;

            // Closed-form 2D polar decomposition for best-fit rigid rotation
            float a00 = 0f, a01 = 0f, a10 = 0f, a11 = 0f;
            for (int i = 0; i < NodeCount; i++)
            {
                float m = Mass[i];
                float px = X[i] - cx;
                float py = Y[i] - cy;
                float qx = RestX[i] * squashX;
                float qy = RestY[i] * squashY;
                a00 += m * px * qx;
                a01 += m * px * qy;
                a10 += m * py * qx;
                a11 += m * py * qy;
            }

            float theta = (float)Math.Atan2(a10 - a01, a00 + a11);
            RotationAngle = theta;

            // Gentle roly-poly righting bias when grounded or free-falling (NOT when held by an ear!)
            float desiredTheta = theta;
            if (!IsGrabbed)
            {
                float diff = NormalizeAngle(TargetTiltBias - theta);
                float righting = IsGrounded ? 0.10f : 0.025f;
                desiredTheta = theta + diff * righting;
            }

            float cosT = (float)Math.Cos(desiredTheta);
            float sinT = (float)Math.Sin(desiredTheta);

            for (int i = 0; i < NodeCount; i++)
            {
                float qx = RestX[i] * squashX;
                float qy = RestY[i] * squashY;
                float gx = cx + cosT * qx - sinT * qy;
                float gy = cy + sinT * qx + cosT * qy;

                // Let ears be slightly more floppy than the core face!
                float nodeAlpha = (V[i] < 0.26f) ? (alpha * 0.72f) : alpha;
                if (IsGrabbed && GrabWeight[i] > 0.25f)
                {
                    // Don't fight the user's pinch on grabbed vertices
                    nodeAlpha *= (1f - GrabWeight[i] * 0.75f);
                }

                X[i] += (gx - X[i]) * nodeAlpha;
                Y[i] += (gy - Y[i]) * nodeAlpha;
            }
        }

        private void UpdateDerivedState()
        {
            float mSum = 0f, cx = 0f, cy = 0f, vx = 0f, vy = 0f;
            float minX = float.MaxValue, minY = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue;

            for (int i = 0; i < NodeCount; i++)
            {
                float m = Mass[i];
                mSum += m;
                cx += m * X[i];
                cy += m * Y[i];
                vx += m * Vx[i];
                vy += m * Vy[i];
                if (X[i] < minX) minX = X[i];
                if (Y[i] < minY) minY = Y[i];
                if (X[i] > maxX) maxX = X[i];
                if (Y[i] > maxY) maxY = Y[i];
            }
            ComX = cx / mSum;
            ComY = cy / mSum;
            ComVx = vx / mSum;
            ComVy = vy / mSum;
            MinX = minX;
            MinY = minY;
            MaxX = maxX;
            MaxY = maxY;

            // Compute internal deformation energy (useful for detecting jiggling/squeezing)
            float cosT = (float)Math.Cos(RotationAngle);
            float sinT = (float)Math.Sin(RotationAngle);
            float deform = 0f;
            for (int i = 0; i < NodeCount; i++)
            {
                float gx = ComX + cosT * RestX[i] - sinT * RestY[i];
                float gy = ComY + sinT * RestX[i] + cosT * RestY[i];
                float dx = X[i] - gx;
                float dy = Y[i] - gy;
                deform += dx * dx + dy * dy;
            }
            TotalDeformEnergy = (float)Math.Sqrt(deform / NodeCount) / Math.Max(1f, PetWidth);
        }

        public struct CatCollisionResult
        {
            public bool Collided;
            public float ImpactSpeed;
            public int TopCatIndex; // 0 = none, 1 = A on top of B, 2 = B on top of A
            public float ContactX;
            public float ContactY;
        }

        public static CatCollisionResult ResolveCatCollision(SoftBodyMesh a, SoftBodyMesh b)
        {
            CatCollisionResult res = new CatCollisionResult();
            // Fast AABB reject with small margin
            if (a.MaxX + 8f < b.MinX || b.MaxX + 8f < a.MinX || a.MaxY + 8f < b.MinY || b.MaxY + 8f < a.MinY)
                return res;

            float dx = b.ComX - a.ComX;
            float dy = b.ComY - a.ComY;
            float horizLimit = (a.PetWidth + b.PetWidth) * 0.41f;
            float vertLimit = (a.PetHeight + b.PetHeight) * 0.40f;

            // Check soft mochi vertical stacking! (One wum sitting/landing on top of another wum's head!)
            if (Math.Abs(dx) < horizLimit * 0.78f && Math.Abs(dy) > vertLimit * 0.42f && Math.Abs(dy) < vertLimit * 1.15f)
            {
                SoftBodyMesh top = (dy > 0f) ? a : b;     // smaller Y is higher on screen
                SoftBodyMesh bot = (dy > 0f) ? b : a;
                float overlapY = top.MaxY - (bot.MinY + bot.PetHeight * 0.16f);
                if (overlapY > -4f && !top.IsGrabbed && !bot.IsGrabbed)
                {
                    float relVy = top.ComVy - bot.ComVy; // >0 means top falling onto bottom
                    if (relVy >= -120f)
                    {
                        res.Collided = true;
                        res.ImpactSpeed = Math.Max(0f, relVy);
                        res.TopCatIndex = (top == a) ? 1 : 2;
                        res.ContactX = 0.5f * (top.ComX + bot.ComX);
                        res.ContactY = top.MaxY;

                        float targetY = bot.MinY + bot.PetHeight * 0.14f;
                        // Support top wum softly & visibly squish bottom wum's head down under the weight!
                        for (int i = 0; i < top.NodeCount; i++)
                        {
                            if (top.Y[i] > targetY)
                            {
                                float pen = top.Y[i] - targetY;
                                top.Y[i] -= pen * 0.72f;
                                if (top.Vy[i] > 0f) top.Vy[i] *= 0.25f;
                            }
                            // Gentle centering & horizontal friction so top wum balances like stacked mochi!
                            top.Vx[i] = top.Vx[i] * 0.86f + bot.ComVx * 0.14f + (bot.ComX - top.ComX) * 0.85f;
                        }
                        for (int i = 0; i < bot.NodeCount; i++)
                        {
                            if (bot.V[i] < 0.45f)
                            {
                                float squishWeight = (0.45f - bot.V[i]) / 0.45f;
                                bot.Vy[i] += Math.Min(260f, Math.Max(35f, overlapY * 14f + Math.Max(0f, relVy * 0.35f))) * squishWeight * 0.16f;
                            }
                        }
                        top.IsStackedOnCat = true;
                        top.IsGrounded = true;
                        return res;
                    }
                }
            }

            // General soft-body elastic collision & bowling momentum exchange!
            float minDist = (a.PetWidth + b.PetWidth) * 0.40f;
            float d2 = dx * dx + dy * dy;
            if (d2 >= minDist * minDist || d2 < 1e-4f) return res;

            float d = (float)Math.Sqrt(d2);
            float overlap = minDist - d;
            float nx = dx / d;
            float ny = dy / d;

            float rvx = b.ComVx - a.ComVx;
            float rvy = b.ComVy - a.ComVy;
            float closing = -(rvx * nx + rvy * ny);

            res.Collided = true;
            res.ImpactSpeed = Math.Max(0f, closing);
            res.ContactX = 0.5f * (a.ComX + b.ComX);
            res.ContactY = 0.5f * (a.ComY + b.ComY);

            float push = overlap * 0.24f;
            float bounceImpulse = Math.Max(overlap * 7.5f, closing * 0.72f);

            for (int i = 0; i < a.NodeCount; i++)
            {
                if (!a.IsGrabbed)
                {
                    a.X[i] -= nx * push;
                    a.Y[i] -= ny * push * 0.65f;
                    a.Vx[i] -= nx * bounceImpulse;
                    a.Vy[i] -= ny * bounceImpulse * 0.65f;
                }
            }
            for (int i = 0; i < b.NodeCount; i++)
            {
                if (!b.IsGrabbed)
                {
                    b.X[i] += nx * push;
                    b.Y[i] += ny * push * 0.65f;
                    b.Vx[i] += nx * bounceImpulse;
                    b.Vy[i] += ny * bounceImpulse * 0.65f;
                }
            }
            return res;
        }

        private static float SignedTriArea(float x0, float y0, float x1, float y1, float x2, float y2)
        {
            return 0.5f * ((x1 - x0) * (y2 - y0) - (y1 - y0) * (x2 - x0));
        }

        private static float NormalizeAngle(float a)
        {
            while (a > (float)Math.PI) a -= (float)(2.0 * Math.PI);
            while (a < -(float)Math.PI) a += (float)(2.0 * Math.PI);
            return a;
        }
    }
}
