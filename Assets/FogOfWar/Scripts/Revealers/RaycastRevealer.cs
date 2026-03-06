using System.Collections;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using FOW;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace FOW
{
    public abstract class RaycastRevealer : FogOfWarRevealer
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct SightSegment
        {
            public float2 Point;
            public float2 Direction;

            public float Radius;
            public float Angle;
            public bool DidHit;

            public SightSegment(float rad, float ang, bool hit, float2 point, float2 dir)
            {
                Radius = rad;
                Angle = ang;
                DidHit = hit;
                Point = point;
                Direction = dir;
            }
        }

        protected override void SetupOnRegister()
        {
            //实例化细化边缘要用的数据
        }


        void SetData()
        {
            for(int i = 0;i < NumberOfPoints; i++)
            {
                //TODO:记录段的方向和距离，圆形视野时实际跳过了这部分
                //ref SightSegment segment = ref View
            }

            ApplyData();//Revealer中
        }


        protected float FirstRayAngle;
        void CalculateRevealerInitialValues()
        {
            SetCachedForward();
            FirstRayAngle = ((-GetEyeRotation() + 360 + 90) % 360) - halfViewAngle;
        }

        //结尾是数字1不是字母l
        public override void LineOfSightPhase1()
        {
            base.LineOfSightPhase1();
            //小写的use才保存数据
            //判断是否启用遮挡
            if (!useOcclusion)
            {
                //不启用遮挡
                //若是圆形视野
                if (CircleIsComplete)
                {
                    SetData();
                    return;
                }
                CalculateRevealerInitialValues();
                //TODO:非圆形
            }
        }

        public override void LineOfSightPhase2()
        {
            if (!useOcclusion)
            {
                return;
            }
            //TODO:非遮挡视野射线检测
        }
    }
}
