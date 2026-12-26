using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Core.Cloth;

public readonly record struct ClothSimMetrics(
    float MaxStretchPct,
    float P99StretchPct,
    float MaxBendRad,
    float P99BendRad,
    float MeanDisplacementM,
    float MaxDisplacementM,
    int CapsulePenetrations);

public sealed class ClothXpbdState
{
    public ClothVec3[] Positions { get; }
    public ClothVec3[] PrevPositions { get; }
    public ClothVec3[] Velocities { get; }
    public ClothVec3[] Normals { get; }
    internal ClothVec3[] Forces { get; }

    public ClothXpbdState(ClothTopology topology)
    {
        ArgumentNullException.ThrowIfNull(topology);
        int n = topology.SimVertexCount;
        Positions = new ClothVec3[n];
        PrevPositions = new ClothVec3[n];
        Velocities = new ClothVec3[n];
        Normals = new ClothVec3[n];
        Forces = new ClothVec3[n];
        ResetToRest(topology);
    }

    public void ResetToRest(ClothTopology topology)
    {
        ArgumentNullException.ThrowIfNull(topology);
        Array.Copy(topology.RestPositions, Positions, topology.SimVertexCount);
        Array.Copy(topology.RestPositions, PrevPositions, topology.SimVertexCount);
        Array.Clear(Velocities);
        Array.Clear(Forces);
        ClothXpbdSolver.RecomputeNormals(topology, this);
    }
}

public static class ClothXpbdSolver
{
    private const float MaxVertexSpeedMps = 22f;
    private const float MaxBendStepMeters = 0.12f;
    private const float MaxEdgeStepMeters = 0.50f;

    public static void Step(
        ClothTopology topology,
        ClothXpbdState state,
        ClothSimParams parameters,
        in ClothWindState wind,
        ReadOnlySpan<ClothCapsule> capsules,
        float dtSeconds,
        ClothLodTier lod = ClothLodTier.Full)
    {
        ArgumentNullException.ThrowIfNull(topology);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(parameters);

        if (lod == ClothLodTier.Rest || !float.IsFinite(dtSeconds) || dtSeconds <= 1e-6f || parameters.MaterialClass == ClothMaterialClass.Rigid)
            return;

        float clampedDt = Math.Clamp(dtSeconds, 1e-4f, 1f / 20f);
        int substeps = lod == ClothLodTier.Full ? Math.Max(parameters.SubstepsFull, 1) : Math.Max(parameters.SubstepsLight, 1);
        int iters = lod == ClothLodTier.Full ? Math.Max(parameters.IterationsFull, 1) : Math.Max(parameters.IterationsLight, 1);
        float sdt = clampedDt / substeps;
        float invSdtSq = 1f / (sdt * sdt);
        float damping = float.IsFinite(parameters.VelocityDamping) && parameters.VelocityDamping > 0f ? parameters.VelocityDamping : 0f;
        float dampFactor = MathF.Exp(-damping * sdt);

        ClothVec3[] pos = state.Positions;
        ClothVec3[] prev = state.PrevPositions;
        ClothVec3[] vel = state.Velocities;
        ClothVec3[] forces = state.Forces;
        float[] invMass = topology.InverseMasses;
        int n = topology.SimVertexCount;

        for (int sub = 0; sub < substeps; sub++)
        {
            ClothWindState subWind = wind with { TimeSeconds = wind.TimeSeconds + sub * sdt };
            AccumulateAerodynamicForces(topology, state, parameters, subWind);

            for (int i = 0; i < n; i++)
            {
                prev[i] = pos[i];
                float w = invMass[i];
                if (w <= 0f)
                {
                    vel[i] = ClothVec3.Zero;
                    continue;
                }

                ClothVec3 localWind = ClothCollisionMath.EvaluateWindAt(pos[i], subWind);
                float relSpeed = (localWind - vel[i]).Length;
                ClothVec3 aeroDv = ComputeSemiImplicitAeroVelocityDelta(forces[i] * w, relSpeed, sdt);
                ClothVec3 v = vel[i] * dampFactor + ClothVec3.Gravity * sdt + aeroDv;
                v = SanitizeVelocity(v);
                vel[i] = v;
                ClothVec3 nextPos = prev[i] + v * sdt;
                pos[i] = IsFinite(nextPos) ? nextPos : prev[i];
            }

            float alphaStretch = parameters.StretchCompliance * invSdtSq;
            float alphaBend = parameters.BendCompliance * invSdtSq;

            for (int it = 0; it < iters; it++)
            {
                SolveEdges(topology, pos, invMass, alphaStretch);
                SolveBends(topology, pos, invMass, alphaBend);
                SolveTethers(topology, pos, invMass, parameters.TetherStiffness);
                SolveCapsules(pos, prev, invMass, capsules, parameters.CollisionThicknessM);
            }

            float invSdt = 1f / sdt;
            for (int i = 0; i < n; i++)
            {
                if (invMass[i] <= 0f)
                {
                    vel[i] = ClothVec3.Zero;
                    continue;
                }
                ClothVec3 v = SanitizeVelocity((pos[i] - prev[i]) * invSdt);
                if (!IsFinite(pos[i]))
                    pos[i] = prev[i];
                vel[i] = v;
            }
        }

        RecomputeNormals(topology, state);
    }

    public static ClothVec3 ComputeSemiImplicitAeroVelocityDelta(ClothVec3 aeroAccel, float relSpeed, float sdt)
    {
        float aeroAccLen = aeroAccel.Length;
        if (aeroAccLen <= 1e-5f || relSpeed <= 1e-5f || sdt <= 0f)
            return ClothVec3.Zero;

        float cappedAcc = MathF.Min(aeroAccLen, 60f);
        float blend = 1f - MathF.Exp(-Math.Clamp((cappedAcc / relSpeed) * sdt, 0f, 6f));
        return aeroAccel * (relSpeed * blend / aeroAccLen);
    }

    public static void RecomputeNormals(ClothTopology topology, ClothXpbdState state)
    {
        ArgumentNullException.ThrowIfNull(topology);
        ArgumentNullException.ThrowIfNull(state);

        ClothVec3[] pos = state.Positions;
        ClothVec3[] nrm = state.Normals;
        int[] tris = topology.Triangles;
        Array.Clear(nrm);

        for (int t = 0; t < tris.Length; t += 3)
        {
            int ia = tris[t];
            int ib = tris[t + 1];
            int ic = tris[t + 2];
            ClothVec3 face = ClothVec3.Cross(pos[ib] - pos[ia], pos[ic] - pos[ia]);
            nrm[ia] += face;
            nrm[ib] += face;
            nrm[ic] += face;
        }

        for (int i = 0; i < nrm.Length; i++)
        {
            ClothVec3 unit = nrm[i].Normalized();
            nrm[i] = unit.LengthSquared > 0.5f ? unit : ClothVec3.UnitY;
        }
    }

    public static ClothSimMetrics MeasureMetrics(
        ClothTopology topology,
        ClothXpbdState state,
        ReadOnlySpan<ClothCapsule> capsules)
    {
        ArgumentNullException.ThrowIfNull(topology);
        ArgumentNullException.ThrowIfNull(state);

        ClothVec3[] pos = state.Positions;
        ClothVec3[] rest = topology.RestPositions;
        var stretches = new List<float>(topology.Edges.Length);
        float maxStretch = 0f;

        for (int i = 0; i < topology.Edges.Length; i++)
        {
            ClothEdgeConstraint e = topology.Edges[i];
            if (e.RestLength <= 1e-5f)
                continue;
            float err = MathF.Abs(ClothVec3.Distance(pos[e.A], pos[e.B]) - e.RestLength) / e.RestLength;
            stretches.Add(err);
            if (err > maxStretch)
                maxStretch = err;
        }

        var bends = new List<float>(topology.Bends.Length);
        float maxBend = 0f;
        for (int i = 0; i < topology.Bends.Length; i++)
        {
            ClothBendConstraint b = topology.Bends[i];
            float angle = ClothTopologyBuilder.ComputeDihedralAngle(pos[b.A], pos[b.B], pos[b.C], pos[b.D]);
            float delta = MathF.Abs(angle - b.RestAngle);
            bends.Add(delta);
            if (delta > maxBend)
                maxBend = delta;
        }

        float sumDisp = 0f;
        float maxDisp = 0f;
        int freeCount = 0;
        int penetrations = 0;

        for (int i = 0; i < pos.Length; i++)
        {
            if (topology.InverseMasses[i] > 0f)
            {
                float d = ClothVec3.Distance(pos[i], rest[i]);
                sumDisp += d;
                if (d > maxDisp)
                    maxDisp = d;
                freeCount++;
            }

            for (int c = 0; c < capsules.Length; c++)
            {
                if (ClothCollisionMath.SignedCapsuleClearance(pos[i], capsules[c]) < -1e-4f)
                    penetrations++;
            }
        }

        return new ClothSimMetrics(
            MaxStretchPct: maxStretch * 100f,
            P99StretchPct: Percentile(stretches, 0.99f) * 100f,
            MaxBendRad: maxBend,
            P99BendRad: Percentile(bends, 0.99f),
            MeanDisplacementM: freeCount > 0 ? sumDisp / freeCount : 0f,
            MaxDisplacementM: maxDisp,
            CapsulePenetrations: penetrations);
    }

    private static void AccumulateAerodynamicForces(
        ClothTopology topology,
        ClothXpbdState state,
        ClothSimParams parameters,
        in ClothWindState wind)
    {
        ClothVec3[] forces = state.Forces;
        Array.Clear(forces);
        if (parameters.AerodynamicDrag <= 0f && parameters.AerodynamicLift <= 0f)
            return;

        ClothVec3[] pos = state.Positions;
        ClothVec3[] vel = state.Velocities;
        int[] tris = topology.Triangles;

        for (int t = 0; t < tris.Length; t += 3)
        {
            int ia = tris[t];
            int ib = tris[t + 1];
            int ic = tris[t + 2];

            ClothVec3 center = (pos[ia] + pos[ib] + pos[ic]) * (1f / 3f);
            ClothVec3 vTri = (vel[ia] + vel[ib] + vel[ic]) * (1f / 3f);
            ClothVec3 cross = ClothVec3.Cross(pos[ib] - pos[ia], pos[ic] - pos[ia]);
            float doubleArea = cross.Length;
            if (doubleArea <= 1e-8f)
                continue;

            ClothVec3 unitNormal = cross / doubleArea;
            float area = 0.5f * doubleArea;
            ClothVec3 localWind = ClothCollisionMath.EvaluateWindAt(center, wind);
            ClothVec3 vRel = localWind - vTri;
            ClothVec3 aero = ClothCollisionMath.ComputeAerodynamicForce(
                vRel, unitNormal, area, parameters.AerodynamicDrag, parameters.AerodynamicLift);

            ClothVec3 perVert = aero * (1f / 3f);
            forces[ia] += perVert;
            forces[ib] += perVert;
            forces[ic] += perVert;
        }
    }

    private static void SolveEdges(ClothTopology topology, ClothVec3[] pos, float[] invMass, float alpha)
    {
        ClothEdgeConstraint[] edges = topology.Edges;
        int[] offsets = topology.EdgeColorOffsets;
        for (int c = 0; c < offsets.Length - 1; c++)
        {
            int start = offsets[c];
            int end = offsets[c + 1];
            for (int i = start; i < end; i++)
            {
                ClothEdgeConstraint e = edges[i];
                float wa = invMass[e.A];
                float wb = invMass[e.B];
                float wSum = wa + wb;
                if (wSum <= 0f)
                    continue;

                ClothVec3 diff = pos[e.A] - pos[e.B];
                float dist = diff.Length;
                if (dist <= 1e-7f)
                    continue;

                float err = dist - e.RestLength;
                float denom = wSum + alpha * e.ComplianceScale;
                float corr = -err / denom;
                if (!float.IsFinite(corr))
                    continue;
                ClothVec3 dir = diff / dist;

                if (wa > 0f)
                    pos[e.A] += dir * Math.Clamp(wa * corr, -MaxEdgeStepMeters, MaxEdgeStepMeters);
                if (wb > 0f)
                    pos[e.B] -= dir * Math.Clamp(wb * corr, -MaxEdgeStepMeters, MaxEdgeStepMeters);
            }
        }
    }

    private static void SolveBends(ClothTopology topology, ClothVec3[] pos, float[] invMass, float alpha)
    {
        ClothBendConstraint[] bends = topology.Bends;
        int[] offsets = topology.BendColorOffsets;
        for (int c = 0; c < offsets.Length - 1; c++)
        {
            int start = offsets[c];
            int end = offsets[c + 1];
            for (int i = start; i < end; i++)
            {
                ClothBendConstraint b = bends[i];
                float wa = invMass[b.A];
                float wb = invMass[b.B];
                float wc = invMass[b.C];
                float wd = invMass[b.D];
                if (wa + wb + wc + wd <= 0f)
                    continue;

                ClothVec3 pa = pos[b.A];
                ClothVec3 pb = pos[b.B];
                ClothVec3 pc = pos[b.C];
                ClothVec3 pd = pos[b.D];

                ClothVec3 e = pb - pa;
                float eLen = e.Length;
                if (eLen <= 1e-6f)
                    continue;

                ClothVec3 p1 = pc - pa;
                ClothVec3 p2 = pd - pa;
                ClothVec3 n1Raw = ClothVec3.Cross(e, p1);
                ClothVec3 n2Raw = ClothVec3.Cross(p2, e);
                float l1 = n1Raw.Length;
                float l2 = n2Raw.Length;
                if (l1 <= 1e-5f || l2 <= 1e-5f)
                    continue;

                ClothVec3 n1 = n1Raw / l1;
                ClothVec3 n2 = n2Raw / l2;
                float dVal = Math.Clamp(ClothVec3.Dot(n1, n2), -0.9999f, 0.9999f);
                float angle = MathF.Acos(dVal);
                float err = angle - b.RestAngle;
                if (MathF.Abs(err) <= 1e-5f)
                    continue;

                float sinTheta = MathF.Sqrt(MathF.Max(1f - dVal * dVal, 1e-6f));
                ClothVec3 qc = (ClothVec3.Cross(n2, e) - ClothVec3.Cross(n1, e) * dVal) / l1;
                ClothVec3 qd = (ClothVec3.Cross(e, n1) - ClothVec3.Cross(e, n2) * dVal) / l2;
                ClothVec3 qb = (ClothVec3.Cross(p1, n2) - ClothVec3.Cross(p1, n1) * dVal) / l1
                             + (ClothVec3.Cross(n1, p2) - ClothVec3.Cross(n2, p2) * dVal) / l2;
                ClothVec3 qa = -(qb + qc + qd);

                float denom = wa * qa.LengthSquared + wb * qb.LengthSquared + wc * qc.LengthSquared + wd * qd.LengthSquared;
                float reg = denom + alpha * b.ComplianceScale * sinTheta * sinTheta;
                if (reg <= 1e-8f)
                    continue;

                float lambda = (err * sinTheta) / reg;
                if (!float.IsFinite(lambda))
                    continue;
                if (wa > 0f) pos[b.A] += ClampStep(qa * (wa * lambda), MaxBendStepMeters);
                if (wb > 0f) pos[b.B] += ClampStep(qb * (wb * lambda), MaxBendStepMeters);
                if (wc > 0f) pos[b.C] += ClampStep(qc * (wc * lambda), MaxBendStepMeters);
                if (wd > 0f) pos[b.D] += ClampStep(qd * (wd * lambda), MaxBendStepMeters);
            }
        }
    }

    private static void SolveTethers(ClothTopology topology, ClothVec3[] pos, float[] invMass, float stiffness)
    {
        if (stiffness <= 0f)
            return;

        ClothTetherConstraint[] tethers = topology.Tethers;
        float k = Math.Clamp(stiffness, 0f, 1f);
        for (int i = 0; i < tethers.Length; i++)
        {
            ClothTetherConstraint t = tethers[i];
            if (invMass[t.Particle] <= 0f)
                continue;

            ClothVec3 diff = pos[t.Particle] - pos[t.Anchor];
            float dist = diff.Length;
            if (dist > t.MaxDistance && dist > 1e-6f)
            {
                float pull = (dist - t.MaxDistance) * k;
                pos[t.Particle] -= (diff / dist) * pull;
            }
        }
    }

    private static void SolveCapsules(
        ClothVec3[] pos,
        ClothVec3[] prev,
        float[] invMass,
        ReadOnlySpan<ClothCapsule> capsules,
        float thickness)
    {
        if (capsules.IsEmpty)
            return;

        for (int i = 0; i < pos.Length; i++)
        {
            if (invMass[i] <= 0f)
                continue;

            for (int c = 0; c < capsules.Length; c++)
            {
                if (ClothCollisionMath.ResolveCapsule(pos[i], prev[i], capsules[c], thickness, out ClothVec3 corrected))
                    pos[i] = corrected;
            }
        }
    }

    private static bool IsFinite(ClothVec3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private static ClothVec3 SanitizeVelocity(ClothVec3 v)
    {
        if (!IsFinite(v))
            return ClothVec3.Zero;
        float vLen = v.Length;
        return vLen > MaxVertexSpeedMps ? v * (MaxVertexSpeedMps / vLen) : v;
    }

    private static ClothVec3 ClampStep(ClothVec3 step, float maxMeters)
    {
        if (!IsFinite(step))
            return ClothVec3.Zero;
        float len = step.Length;
        return len > maxMeters ? step * (maxMeters / len) : step;
    }

    private static float Percentile(List<float> values, float q)
    {
        if (values.Count == 0)
            return 0f;
        values.Sort();
        int idx = Math.Clamp((int)MathF.Ceiling(q * values.Count) - 1, 0, values.Count - 1);
        return values[idx];
    }
}
