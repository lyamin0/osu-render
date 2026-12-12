using System.Numerics;

namespace OsuRender.Core.Beatmaps;

public sealed class SliderPath
{
    private readonly List<Vector2> _calculatedPath = new();
    private readonly List<double> _cumulativeLength = new();

    public IReadOnlyList<Vector2> Points => _calculatedPath;
    public double TotalLength => _cumulativeLength.Count > 0 ? _cumulativeLength[^1] : 0.0;

    private const int MaxBezierOutputPoints = 8192;

    public void Calculate(CurveType curveType, IReadOnlyList<Vector2> controlPoints, double expectedDistance)
    {
        _calculatedPath.Clear();
        _cumulativeLength.Clear();

        if (controlPoints.Count == 0) return;

        // Filter non-finite coordinates defensively
        var finitePts = new List<Vector2>(controlPoints.Count);
        for (int i = 0; i < controlPoints.Count; i++)
        {
            var pt = controlPoints[i];
            if (float.IsFinite(pt.X) && float.IsFinite(pt.Y))
                finitePts.Add(pt);
        }
        if (finitePts.Count == 0) return;

        if (finitePts.Count == 1)
        {
            _calculatedPath.Add(finitePts[0]);
            _cumulativeLength.Add(0.0);
            return;
        }

        switch (curveType)
        {
            case CurveType.Linear:
                BuildLinear(finitePts);
                break;
            case CurveType.Perfect:
                if (finitePts.Count == 3 && TryBuildPerfectCircle(finitePts[0], finitePts[1], finitePts[2]))
                    break;
                BuildBezier(finitePts);
                break;
            case CurveType.Catmull:
                BuildCatmull(finitePts);
                break;
            case CurveType.Bezier:
            default:
                BuildBezier(finitePts);
                break;
        }

        if (_calculatedPath.Count == 0)
            _calculatedPath.Add(finitePts[0]);

        TrimAndComputeLengths(expectedDistance);
    }

    public Vector2 PositionAt(double progress)
    {
        if (_calculatedPath.Count == 0) return Vector2.Zero;
        if (_calculatedPath.Count == 1 || TotalLength <= 0) return _calculatedPath[0];

        double d = Math.Clamp(progress, 0.0, 1.0) * TotalLength;
        int idx = IndexOfDistance(d);
        double d0 = _cumulativeLength[idx];
        double d1 = _cumulativeLength[idx + 1];
        if (d1 - d0 < 1e-6)
            return _calculatedPath[idx];
        float t = (float)((d - d0) / (d1 - d0));
        return Vector2.Lerp(_calculatedPath[idx], _calculatedPath[idx + 1], t);
    }

    public List<Vector2> GetPathRange(double startProgress, double endProgress)
    {
        var result = new List<Vector2>();
        GetPathRange(startProgress, endProgress, result);
        return result;
    }

    public void GetPathRange(double startProgress, double endProgress, List<Vector2> dst)
    {
        dst.Clear();
        if (_calculatedPath.Count == 0) return;
        if (_calculatedPath.Count == 1 || TotalLength <= 0)
        {
            dst.Add(_calculatedPath[0]);
            return;
        }

        double startD = Math.Clamp(startProgress, 0.0, 1.0) * TotalLength;
        double endD = Math.Clamp(endProgress, 0.0, 1.0) * TotalLength;
        if (endD < startD)
            (startD, endD) = (endD, startD);

        int i0 = IndexOfDistance(startD);
        int i1 = IndexOfDistance(endD);

        dst.Add(InterpolateAtIndex(i0, startD));
        for (int i = i0 + 1; i <= i1; i++)
        {
            if (Vector2.DistanceSquared(_calculatedPath[i], dst[^1]) > 1e-4f)
                dst.Add(_calculatedPath[i]);
        }
        var endPt = InterpolateAtIndex(i1, endD);
        if (Vector2.DistanceSquared(endPt, dst[^1]) > 1e-4f)
            dst.Add(endPt);
    }

    private Vector2 InterpolateAtIndex(int idx, double d)
    {
        double d0 = _cumulativeLength[idx];
        double d1 = _cumulativeLength[idx + 1];
        if (d1 - d0 < 1e-6) return _calculatedPath[idx];
        float t = (float)((d - d0) / (d1 - d0));
        return Vector2.Lerp(_calculatedPath[idx], _calculatedPath[idx + 1], t);
    }

    private int IndexOfDistance(double d)
    {
        int lo = 0, hi = _cumulativeLength.Count - 2;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            if (_cumulativeLength[mid] <= d)
                lo = mid;
            else
                hi = mid - 1;
        }
        return lo;
    }

    private void BuildLinear(IReadOnlyList<Vector2> pts)
    {
        for (int i = 0; i < pts.Count; i++)
            _calculatedPath.Add(pts[i]);
    }

    private void BuildBezier(IReadOnlyList<Vector2> pts)
    {
        int start = 0;
        for (int i = 0; i < pts.Count; i++)
        {
            bool isBreak = i == pts.Count - 1 || (i < pts.Count - 1 && pts[i] == pts[i + 1]);
            if (isBreak)
            {
                int count = i - start + 1;
                if (count == 1)
                {
                    AddPointIfDifferent(pts[start]);
                }
                else if (count == 2)
                {
                    AddPointIfDifferent(pts[start]);
                    AddPointIfDifferent(pts[start + 1]);
                }
                else if (count > 2)
                {
                    ApproximateBezierSegment(pts, start, count);
                }
                start = i + 1;
            }
        }
    }

    private void ApproximateBezierSegment(IReadOnlyList<Vector2> pts, int offset, int count)
    {
        // Adaptive subdivision using flatness test with depth/point budget guard
        var control = new Vector2[count];
        for (int i = 0; i < count; i++)
            control[i] = pts[offset + i];

        var toFlatten = new Stack<(Vector2[] Buf, int Depth)>();
        var freeBuffers = new Stack<Vector2[]>();
        toFlatten.Push((control, 0));

        var leftChild = new Vector2[count];
        var subdivisionBuffer1 = new Vector2[count];
        var subdivisionBuffer2 = new Vector2[count];
        var subdivisionWorkBuf = new Vector2[count];
        var mergedBuffer = new Vector2[count * 2 - 1];

        const float toleranceSq = 0.25f * 0.25f;
        const int MaxDepth = 14;

        while (toFlatten.Count > 0)
        {
            var (parent, depth) = toFlatten.Pop();
            if (_calculatedPath.Count >= MaxBezierOutputPoints || depth >= MaxDepth || IsFlatEnough(parent, toleranceSq))
            {
                ApproximateBezierPiece(parent, leftChild, subdivisionBuffer2, subdivisionWorkBuf, mergedBuffer);
                freeBuffers.Push(parent);
                continue;
            }

            var rightChild = freeBuffers.Count > 0 ? freeBuffers.Pop() : new Vector2[count];
            SubdivideBezier(parent, leftChild, rightChild, subdivisionBuffer1);
            Array.Copy(leftChild, parent, count);

            toFlatten.Push((rightChild, depth + 1));
            toFlatten.Push((parent, depth + 1));
        }

        AddPointIfDifferent(pts[offset + count - 1]);
    }

    private static bool IsFlatEnough(Vector2[] cp, float toleranceSq)
    {
        for (int i = 1; i < cp.Length - 1; i++)
        {
            var d = cp[i - 1] - 2 * cp[i] + cp[i + 1];
            if (d.LengthSquared() > toleranceSq * 4)
                return false;
        }
        return true;
    }

    private static void SubdivideBezier(Vector2[] cp, Vector2[] l, Vector2[] r, Vector2[] buf)
    {
        int count = cp.Length;
        Array.Copy(cp, buf, count);
        for (int i = 0; i < count; i++)
        {
            l[i] = buf[0];
            r[count - i - 1] = buf[count - i - 1];
            for (int j = 0; j < count - i - 1; j++)
                buf[j] = (buf[j] + buf[j + 1]) * 0.5f;
        }
    }

    private void ApproximateBezierPiece(Vector2[] cp, Vector2[] l, Vector2[] r, Vector2[] workBuf, Vector2[] merged)
    {
        int count = cp.Length;
        SubdivideBezier(cp, l, r, workBuf);

        // Put left + right together
        for (int i = 0; i < count; i++)
            merged[i] = l[i];
        for (int i = 1; i < count; i++)
            merged[count - 1 + i] = r[i];

        AddPointIfDifferent(cp[0]);
        for (int i = 1; i < count - 1; i++)
        {
            if (_calculatedPath.Count >= MaxBezierOutputPoints) break;
            int idx = 2 * i;
            var p = 0.25f * (merged[idx - 1] + 2 * merged[idx] + merged[idx + 1]);
            AddPointIfDifferent(p);
        }
    }

    private bool TryBuildPerfectCircle(Vector2 a, Vector2 b, Vector2 c)
    {
        double ax = a.X, ay = a.Y;
        double bx = b.X, by = b.Y;
        double cx = c.X, cy = c.Y;

        double aSq = (bx - cx) * (bx - cx) + (by - cy) * (by - cy);
        double bSq = (ax - cx) * (ax - cx) + (ay - cy) * (ay - cy);
        double cSq = (ax - bx) * (ax - bx) + (ay - by) * (ay - by);

        if (aSq < 1e-4 || bSq < 1e-4 || cSq < 1e-4)
            return false;

        double s = aSq * (bSq + cSq - aSq);
        double t = bSq * (aSq + cSq - bSq);
        double u = cSq * (aSq + bSq - cSq);
        double sum = s + t + u;

        if (Math.Abs(sum) < 1e-3)
            return false;

        double cenX = (s * ax + t * bx + u * cx) / sum;
        double cenY = (s * ay + t * by + u * cy) / sum;
        Vector2 centre = new((float)cenX, (float)cenY);

        double dax = ax - cenX, day = ay - cenY;
        double dbx = bx - cenX, dby = by - cenY;
        double dcx = cx - cenX, dcy = cy - cenY;

        double r = Math.Sqrt(dax * dax + day * day);
        if (r > 100000.0 || r < 1e-3)
            return false;

        double thetaStart = Math.Atan2(day, dax);
        double thetaMid = Math.Atan2(dby, dbx);
        double thetaEnd = Math.Atan2(dcy, dcx);

        while (thetaMid < thetaStart)
            thetaMid += 2 * Math.PI;
        while (thetaEnd < thetaStart)
            thetaEnd += 2 * Math.PI;

        double dir = 1.0;
        double thetaRange = thetaEnd - thetaStart;

        if (thetaMid > thetaEnd)
        {
            dir = -1.0;
            thetaRange = 2 * Math.PI - thetaRange;
        }

        const double tolerance = 0.125;
        int amountPoints = 2 * r <= tolerance ? 2 : Math.Max(2, (int)Math.Ceiling(thetaRange / (2 * Math.Acos(1 - tolerance / r))));
        amountPoints = Math.Min(amountPoints, 4096);

        for (int i = 0; i < amountPoints; i++)
        {
            double fract = (double)i / (amountPoints - 1);
            double theta = thetaStart + dir * fract * thetaRange;
            Vector2 p = centre + new Vector2((float)(Math.Cos(theta) * r), (float)(Math.Sin(theta) * r));
            AddPointIfDifferent(p);
        }

        return true;
    }

    private void BuildCatmull(IReadOnlyList<Vector2> pts)
    {
        const int detail = 50;
        for (int j = 0; j < pts.Count - 1; j++)
        {
            var v1 = j > 0 ? pts[j - 1] : pts[j];
            var v2 = pts[j];
            var v3 = j < pts.Count - 1 ? pts[j + 1] : v2 + v2 - v1;
            var v4 = j < pts.Count - 2 ? pts[j + 2] : v3 + v3 - v2;

            for (int k = 0; k < detail; k++)
                AddPointIfDifferent(CatmullFindPoint(v1, v2, v3, v4, (float)k / detail));
        }
        AddPointIfDifferent(pts[^1]);
    }

    private static Vector2 CatmullFindPoint(Vector2 v1, Vector2 v2, Vector2 v3, Vector2 v4, float t)
    {
        float t2 = t * t;
        float t3 = t * t2;
        return 0.5f * (
            2f * v2 +
            (-v1 + v3) * t +
            (2f * v1 - 5f * v2 + 4f * v3 - v4) * t2 +
            (-v1 + 3f * v2 - 3f * v3 + v4) * t3);
    }

    private void AddPointIfDifferent(Vector2 p)
    {
        if (_calculatedPath.Count == 0 || Vector2.DistanceSquared(_calculatedPath[^1], p) > 1e-6f)
            _calculatedPath.Add(p);
    }

    private void TrimAndComputeLengths(double expectedDistance)
    {
        if (_calculatedPath.Count == 0) return;
        if (_calculatedPath.Count == 1)
        {
            _cumulativeLength.Add(0.0);
            return;
        }

        double total = 0.0;
        _cumulativeLength.Add(0.0);
        for (int i = 1; i < _calculatedPath.Count; i++)
        {
            double seg = Vector2.Distance(_calculatedPath[i - 1], _calculatedPath[i]);
            total += seg;
            _cumulativeLength.Add(total);
        }

        if (expectedDistance <= 0 || !double.IsFinite(expectedDistance))
        {
            var start = _calculatedPath[0];
            _calculatedPath.Clear();
            _calculatedPath.Add(start);
            _cumulativeLength.Clear();
            _cumulativeLength.Add(0.0);
            return;
        }

        if (total < expectedDistance && _calculatedPath.Count >= 2)
        {
            // Extend last segment to match expectedDistance (osu!stable behaviour)
            var dir = _calculatedPath[^1] - _calculatedPath[^2];
            float len = dir.Length();
            if (len > 1e-5f)
            {
                dir /= len;
                double remaining = expectedDistance - total;
                _calculatedPath.Add(_calculatedPath[^1] + dir * (float)remaining);
                _cumulativeLength.Add(expectedDistance);
            }
        }
        else if (total > expectedDistance)
        {
            // Trim to expectedDistance
            while (_cumulativeLength.Count > 1 && _cumulativeLength[^2] >= expectedDistance)
            {
                _calculatedPath.RemoveAt(_calculatedPath.Count - 1);
                _cumulativeLength.RemoveAt(_cumulativeLength.Count - 1);
            }

            if (_calculatedPath.Count >= 2)
            {
                double prevLen = _cumulativeLength[^2];
                double segLen = _cumulativeLength[^1] - prevLen;
                if (segLen > 1e-6)
                {
                    float t = (float)((expectedDistance - prevLen) / segLen);
                    _calculatedPath[^1] = Vector2.Lerp(_calculatedPath[^2], _calculatedPath[^1], t);
                    _cumulativeLength[^1] = expectedDistance;
                }
            }
        }
    }
}
