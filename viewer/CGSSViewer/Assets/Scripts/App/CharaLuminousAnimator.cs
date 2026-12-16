using System.Collections.Generic;
using UnityEngine;

namespace CGSSViewer.App
{
    /// <summary>
    /// Animates <c>Cygames/3DLive/Chara/CharaTexLuminous</c> (<c>_LumScrPos</c>)
    /// on SSR costume materials, porting <c>Character3DBase.TextureLuminous</c>
    /// (<c>_lumCurveCtrlPt1..4</c>, <c>_lumScrSpd</c>, <c>_lumScrRev</c>).
    /// </summary>
    public sealed class CharaLuminousAnimator : MonoBehaviour
    {
        static readonly int PropScrPos = Shader.PropertyToID("_LumScrPos");

        sealed class Entry
        {
            public Material Material;
            public CuttTimeline.StageMatInfo Info;
            public AnimationCurve Curve;
            public float MinTime;
            public float MaxTime;
            public float Speed;
            public bool Reverse;
            public float AccumTime;
        }

        readonly List<Entry> _entries = new List<Entry>();

        public bool TryGetInfo(Material mat, out CuttTimeline.StageMatInfo info)
        {
            if (mat != null)
            {
                for (int i = 0; i < _entries.Count; i++)
                {
                    if (_entries[i].Material == mat)
                    {
                        info = _entries[i].Info;
                        return true;
                    }
                }
            }
            info = default;
            return false;
        }

        public void AddMaterial(Material mat, CuttTimeline.StageMatInfo info)
        {
            if (mat == null) return;
            for (int i = 0; i < _entries.Count; i++)
                if (_entries[i].Material == mat) return;

            var curve = BuildCurve(info, out float minT, out float maxT);
            bool rev = info.LumScrRev > 0.5f;
            float spd = info.LumScrSpd;
            float startT = rev ? maxT : minT;

            var entry = new Entry
            {
                Material = mat,
                Info = info,
                Curve = curve,
                MinTime = minT,
                MaxTime = maxT,
                Speed = spd,
                Reverse = rev,
                AccumTime = startT,
            };
            _entries.Add(entry);
            mat.SetFloat(PropScrPos, curve.Evaluate(startT));
        }

        void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                var e = _entries[i];
                if (e.Material == null)
                {
                    _entries.RemoveAt(i);
                    continue;
                }

                float span = e.MaxTime - e.MinTime;
                if (span > 1e-4f && Mathf.Abs(e.Speed) > 1e-5f)
                {
                    if (e.Reverse)
                    {
                        e.AccumTime -= dt * e.Speed;
                        if (e.AccumTime < e.MinTime)
                            e.AccumTime = e.MaxTime;
                    }
                    else
                    {
                        e.AccumTime += dt * e.Speed;
                        if (e.AccumTime >= e.MaxTime)
                            e.AccumTime = e.MinTime;
                    }
                }
                e.Material.SetFloat(PropScrPos, e.Curve.Evaluate(e.AccumTime));
            }
        }

        static AnimationCurve BuildCurve(CuttTimeline.StageMatInfo info, out float minTime, out float maxTime)
        {
            var pts = new[] { info.LumCurvePt1, info.LumCurvePt2, info.LumCurvePt3, info.LumCurvePt4 };
            int cnt = Mathf.Clamp(info.LumCurveCtrlPtCnt, 0, 4);

            var curve = new AnimationCurve();
            for (int i = 0; i < cnt; i++)
            {
                Vector4 p = pts[i];
                curve.AddKey(new Keyframe(p.x, p.y, p.z, p.w));
            }

            if (curve.length < 2)
            {
                curve = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);
                minTime = 0f;
                maxTime = 1f;
                return curve;
            }

            minTime = curve.keys[0].time;
            maxTime = curve.keys[curve.length - 1].time;
            if (maxTime <= minTime + 1e-4f)
            {
                minTime = 0f;
                maxTime = 1f;
            }
            return curve;
        }
    }
}
