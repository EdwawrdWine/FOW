using System.Collections;
using System.Collections.Generic;
using FOW;
using UnityEngine;

public class PartialHider
{
    public Material HiderMaterial;
    private bool _initialized = false;
    
    public PartialHider(Material mat)
    {
        HiderMaterial = mat;
    }

    public void Register()
    {
        if (!FogOfWarWorld.PartialHiders.Contains(this))
        {
            FogOfWarWorld.PartialHiders.Add(this);
        }
        if (!_initialized)
        {
            InitializeMaterial();
        }
    }

    public void Deregister()
    {
        if (FogOfWarWorld.PartialHiders.Contains(this))
        {
            FogOfWarWorld.PartialHiders.Remove(this);
        }
    }

    void InitializeMaterial()
    {
        _initialized = true;
        FogOfWarWorld.instance.InitializeFogProperties(HiderMaterial);//初始化迷雾材质属性，设平面上方向绑缓冲区等
        FogOfWarWorld.instance.UpdateMaterialProperties(HiderMaterial);//更新材质属性
        FogOfWarWorld.instance.SetNumRevealers(HiderMaterial);//设材质的Revealer数量属性
    }
}
