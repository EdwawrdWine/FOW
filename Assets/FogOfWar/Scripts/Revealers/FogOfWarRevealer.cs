using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class FogOfWarRevealer : MonoBehaviour
{
    [NonSerialized] public bool CurrentlyStaticRevealer = false;

    public void RevealHiders()
    {
        //TODO:完成判断空间加速，选Hash方法或Legacy方法
    }

    public void RegisterRevealer()
    {

    }

    public virtual void SetCachedRayDistance()
    {

    }

    public virtual void LineOfSightPhasel()
    {
        //TODO:设定视野位置;设置位置，高度;numberofpoints = 0
    }

    public virtual void LineOfSightPhase2()
    {
        //?什么都没做
    }
}
