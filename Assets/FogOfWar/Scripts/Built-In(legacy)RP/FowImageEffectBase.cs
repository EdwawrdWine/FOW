using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace FOW
{
    [ExecuteInEditMode]
    [RequireComponent(typeof(Camera))]
    [ImageEffectAllowedInSceneView]
    public abstract class FowImageEffectBase : MonoBehaviour
    {
        Camera cam;

        private void Awake()
        {
            SetCamera();
        }
        void SetCamera()
        {
            if (cam)
            {
                return;
            }
            cam = GetComponent<Camera>();
            cam.depthTextureMode = DepthTextureMode.Depth | DepthTextureMode.DepthNormals;
        }

        private void OnPreRender()
        {
            if (!FogOfWarWorld.instance)
            {
                return;
            }
            if (!FogOfWarWorld.instance.is2D)
            {
                Matrix4x4 camToWorldMatrix = cam.cameraToWorldMatrix;

                FogOfWarWorld.instance.FogOfWarMaterial.SetMatrix("_camToWorldMatrix", camToWorldMatrix);
            }
            else
            {
                //TODO:2D
                Matrix4x4 camToWorldMatrix = cam.cameraToWorldMatrix;

                FogOfWarWorld.instance.FogOfWarMaterial.SetMatrix("_camToWorldMatrix", camToWorldMatrix);
            }
        }

        protected void RenderImage(RenderTexture src, RenderTexture dest)
        {
            if (!FogOfWarWorld.instance || !FogOfWarWorld.instance.enabled)
            {
                Graphics.Blit(src, dest);//∑µªÿ‘≠Õº
                return;
            }

            FogOfWarWorld.OnPreRenderFog();

            if (FogOfWarWorld.instance.GetFowAppearance() == FogOfWarWorld.FogOfWarAppearance.None)
            {
                Graphics.Blit(src, dest);
            }
            else
            {
                Graphics.Blit(src, dest, FogOfWarWorld.instance.FogOfWarMaterial);
            }
        }
    }
}