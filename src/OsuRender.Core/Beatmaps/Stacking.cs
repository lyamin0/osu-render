using System.Numerics;

namespace OsuRender.Core.Beatmaps;

public static class Stacking
{
    private const float StackDistance = 3f;

    public static void ApplyStacking(Beatmap map, double preemptMs)
    {
        var objects = map.HitObjects;
        int count = objects.Count;
        foreach (var obj in objects)
            obj.StackHeight = 0;

        if (count == 0) return;

        double stackThreshold = preemptMs * map.StackLeniency;

        if (map.FormatVersion >= 6)
            ApplyModernStacking(objects, stackThreshold);
        else
            ApplyLegacyStacking(objects, stackThreshold);
    }

    private static void ApplyModernStacking(List<HitObject> objects, double stackThreshold)
    {
        int extendedEndIndex = objects.Count - 1;
        for (int i = extendedEndIndex; i > 0; i--)
        {
            int n = i;
            var objectI = objects[i];
            if (objectI.StackHeight != 0 || objectI is Spinner)
                continue;

            if (objectI is HitCircle)
            {
                while (--n >= 0)
                {
                    var objectN = objects[n];
                    if (objectN is Spinner) continue;

                    double endTime = objectN.EndTime;
                    if (objectI.Time - endTime > stackThreshold)
                        break;

                    var endPos = objectN is Slider s ? s.EndPosition : objectN.Position;
                    if (objectN is Slider && Vector2.Distance(endPos, objectI.Position) < StackDistance)
                    {
                        int offset = objectI.StackHeight - objectN.StackHeight + 1;
                        for (int j = n + 1; j <= i; j++)
                        {
                            var objectJ = objects[j];
                            if (Vector2.Distance(endPos, objectJ.Position) < StackDistance)
                                objectJ.StackHeight -= offset;
                        }
                        break;
                    }

                    if (Vector2.Distance(objectN.Position, objectI.Position) < StackDistance)
                    {
                        objectN.StackHeight = objectI.StackHeight + 1;
                        objectI = objectN;
                    }
                }
            }
            else if (objectI is Slider)
            {
                while (--n >= 0)
                {
                    var objectN = objects[n];
                    if (objectN is Spinner) continue;

                    if (objectI.Time - objectN.Time > stackThreshold)
                        break;

                    var objectNEndPos = objectN is Slider s ? s.EndPosition : objectN.Position;
                    if (Vector2.Distance(objectNEndPos, objectI.Position) < StackDistance)
                    {
                        objectN.StackHeight = objectI.StackHeight + 1;
                        objectI = objectN;
                    }
                }
            }
        }
    }

    private static void ApplyLegacyStacking(List<HitObject> objects, double stackThreshold)
    {
        for (int i = 0; i < objects.Count; i++)
        {
            var curr = objects[i];
            if (curr is Spinner)
                continue;
            if (curr.StackHeight != 0 && curr is not Slider)
                continue;

            double startTime = curr.EndTime;
            int sliderStack = 0;

            for (int j = i + 1; j < objects.Count; j++)
            {
                if (objects[j].Time - stackThreshold > startTime)
                    break;

                var objJ = objects[j];
                if (objJ is Spinner)
                    continue;
                var endPos = curr is Slider s ? s.EndPosition : curr.Position;

                if (Vector2.Distance(objJ.Position, curr.Position) < StackDistance)
                {
                    curr.StackHeight++;
                    startTime = objJ.EndTime;
                }
                else if (Vector2.Distance(objJ.Position, endPos) < StackDistance)
                {
                    sliderStack++;
                    objJ.StackHeight -= sliderStack;
                    startTime = objJ.EndTime;
                }
            }
        }
    }
}
