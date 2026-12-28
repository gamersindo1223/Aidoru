using System;
using CGSSViewer.App;
using UnityEngine;

namespace CGSSViewer.EditorTools
{
    public static class LipSyncCheck
    {
        // Unity -batchmode -executeMethod CGSSViewer.EditorTools.LipSyncCheck.Run -quit
        public static void Run()
        {
            var tl = new CuttTimeline();
            tl.SlotMouthKeys[1].Add(new CuttTimeline.FacialMouthKey { Mouth = 7 });
            tl.SlotMouthKeys[0].Add(new CuttTimeline.FacialMouthKey { Frame = 20, Mouth = 13 });
            tl.SlotMouthKeys[0].Add(new CuttTimeline.FacialMouthKey { Frame = 30, IsNop = true });
            void Cue(int frame, int mask, int vowel, bool small = false) =>
                tl.LipSyncKeys.Add(new CuttTimeline.LipSyncKey { Frame = frame, CharacterMask = mask, Vowel = vowel, IsSmall = small, Speed = 10 });
            Cue(0, 31, 7);
            Cue(10, 3, 1);
            Cue(14, 3, 7);
            Cue(16, 3, 2);
            Cue(24, 1, 5, true);
            Cue(24, 2, 3);
            Cue(50, 2, 1);
            Cue(70, 1, 4);
            tl.CenterEyeKeys.Add(new CuttTimeline.FacialEyeKey { EyeL = 10, EyeR = 10 });
            tl.CenterEyeKeys.Add(new CuttTimeline.FacialEyeKey { Frame = 30, IsNop = true, IsBlink = true });
            void Check(int slot, float frame, int mouth, float blend = 1f, int size = 1)
            {
                if (!tl.EvaluateSlotFacial(slot, frame / CuttTimeline.TargetFps, out var st) ||
                    st.ToMouth.Mouth != mouth || st.ToMouth.MouthSize != size || Mathf.Abs(st.MouthBlend - blend) > 0.001f)
                    throw new Exception($"Slot {slot} frame {frame}: {st.ToMouth.Mouth}/{st.ToMouth.MouthSize} @ {st.MouthBlend}");
            }
            Check(1, 12, 1);
            Check(1, 15, 7);
            Check(1, 16, 2, 0.5f);
            Check(0, 26, 13, size: 0);
            Check(1, 28, 3);
            Check(0, 36, 5, size: 0);
            Check(2, 36, 7);
            Check(0, 60, 6);
            Check(1, 60, 1);
            Check(1, 80, 6);
            Check(0, 80, 4);
            Check(1, 16, 2, 0.5f);
            tl.EvaluateSlotFacial(0, 1f, out var eyes);
            if (eyes.HasEyeKey || eyes.EyeL != 0 || eyes.EyeR != 0 || !eyes.EyeKeyBlink || eyes.EyeKeyFrame != 30)
                throw new Exception("Nop must release the previous eye pose and keep the blink cue");
            Debug.Log("Lip sync check passed");

            var motion = new CuttTimeline.MotionKey { Start = 366f / 60, Head = -13461, Speed = 0.01f, Length = 64f / 60 };
            if (!motion.TrySampleTime(motion.Start, false, out float local) || Mathf.Abs(local - 134.61f) > 0.0001f ||
                motion.TrySampleTime(430f / 60, false, out _) || !motion.TrySampleTime(10f, true, out local) ||
                Mathf.Abs(local - (motion.Length - motion.Head) * motion.Speed) > 0.0001f)
                throw new Exception("Motion offset, end frame or terminal pose failed");
            motion.Head = 81.66f;
            if (motion.TrySampleTime(motion.Start, false, out _)) throw new Exception("Premature overwrite");

            var camera = new CuttTimeline();
            camera.PosKeys.Add(new CuttTimeline.PosKey { Frame = 10 });
            camera.PosKeys.Add(new CuttTimeline.PosKey { Frame = 20, InterpolateType = 1 });
            camera.PosKeys.Add(new CuttTimeline.PosKey { Frame = 21, Disabled = true });
            camera.CameraMasks.Add(new CuttTimeline.CameraMask { Name = "a", Rotation = Quaternion.identity });
            camera.CameraMasks.Add(new CuttTimeline.CameraMask { Name = "b", Position = Vector3.right, Rotation = Quaternion.identity });
            camera.CameraMasks.Add(default);
            if (camera.TryCameraMask(0, out _) || !camera.TryCameraMask(0.25f, out var mid) || mid.Name != "a" ||
                mid.Position != Vector3.right * 0.5f || mid.Projection != Vector3.one ||
                !camera.TryCameraMask(20f / 60, out var end) || end.Name != "b" || camera.TryCameraMask(21f / 60, out _) ||
                !camera.TryCameraMask(10f / 60, out var start) || start.Name != "a")
                throw new Exception("Camera mask interpolation, switch, disable or reverse seek failed");
        }
    }
}
