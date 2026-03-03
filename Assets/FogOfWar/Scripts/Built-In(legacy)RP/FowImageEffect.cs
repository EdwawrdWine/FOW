using System.Collections;
using System.Collections.Generic;
using UnityEngine;
namespace FOW
{
    public class FowImageEffect : FowImageEffectBase
    {
        private void OnRenderImage(RenderTexture source, RenderTexture destination)
        {
            RenderImage(source, destination);
        }
    }
}
