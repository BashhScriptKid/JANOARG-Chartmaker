// Packs the render camera's colour target into planar I420 (yuv420p), BT.709
// limited range, so ffmpeg is fed finished frames: no vflip, no rgba -> yuv
// conversion, and 1.5 bytes per pixel to read back instead of 4.
//
// The result is a flat byte stream  [ Y: W*H ][ U: W/2*H/2 ][ V: W/2*H/2 ]  stored
// four bytes per texel in an ARGB32 target of Wt x Ht texels (Wt*Ht*4 >= stream
// length; the tail is padding). Packing four bytes per texel, rather than writing
// one byte per pixel into an R8 target, keeps the target in a format that both the
// async readback and Texture2D.ReadPixels accept on every graphics API.
//
// Memory row 0 of the readback is the bottom of the target on OpenGL/Vulkan-style
// readbacks, so the shader writes stream byte 0 into the bottom row unless _Flip
// says the API reads back top-down.
//
// D3D and Metal keep ARGB32 as BGRA in memory, so _Bgra swaps the channels to make
// the bytes land in stream order.
Shader "Hidden/JANOARG/I420Pack"
{
    Properties { _MainTex ("Source", 2D) = "white" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always Blend Off
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #pragma target 3.5
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _Dim;   // x = W, y = H (image), z = Wt, w = Ht (packed target, texels)
            float2 _Opts;  // x = 1 to reverse memory row order, y = 1 for BGRA memory order

            // Pixel-centre fetch, x/yTop in top-down image pixel coordinates. Returns
            // the gamma-encoded values, which are the bytes the target actually
            // stores and what the old RGBA pipe handed ffmpeg.
            float3 Fetch(float x, float yTop)
            {
                float2 uv = float2((x + 0.5) / _Dim.x, (_Dim.y - yTop - 0.5) / _Dim.y);
                float3 c = tex2Dlod(_MainTex, float4(uv, 0, 0)).rgb;
            #ifndef UNITY_COLORSPACE_GAMMA
                c = LinearToGammaSpaceExact(c);
            #endif
                return c;
            }

            float Luma(float3 rgb) { return dot(rgb, float3(0.2126, 0.7152, 0.0722)); }

            // Byte k of the I420 stream, normalised for an 8-bit target.
            float PlanarByte(uint k)
            {
                uint W = (uint)_Dim.x;
                uint H = (uint)_Dim.y;
                uint ySize = W * H;
                uint cw = W / 2;
                uint plane = cw * (H / 2);

                if (k >= ySize + 2 * plane) return 128.0 / 255.0; // padding

                if (k < ySize)
                {
                    float y = Luma(Fetch((float)(k % W), (float)(k / W)));
                    return (16.0 + 219.0 * y) / 255.0;
                }

                uint j = k - ySize;
                bool isV = j >= plane;
                if (isV) j -= plane;

                float x0 = (float)(2 * (j % cw));
                float y0 = (float)(2 * (j / cw));
                float3 rgb = 0.25 * (Fetch(x0, y0) + Fetch(x0 + 1, y0)
                                   + Fetch(x0, y0 + 1) + Fetch(x0 + 1, y0 + 1));
                float y = Luma(rgb);
                float e = isV ? (rgb.r - y) / 1.5748 : (rgb.b - y) / 1.8556;
                return (128.0 + 224.0 * e) / 255.0;
            }

            float4 frag(v2f_img i) : SV_Target
            {
                uint Wt = (uint)_Dim.z;
                uint Ht = (uint)_Dim.w;

                float rowF = _Opts.x > 0.5 ? 1.0 - i.uv.y : i.uv.y;
                uint row = min((uint)floor(rowF * _Dim.w), Ht - 1);
                uint col = min((uint)floor(i.uv.x * _Dim.z), Wt - 1);
                uint k0 = (row * Wt + col) * 4;

                float4 b = float4(PlanarByte(k0), PlanarByte(k0 + 1),
                                  PlanarByte(k0 + 2), PlanarByte(k0 + 3));
                return _Opts.y > 0.5 ? b.zyxw : b;
            }
            ENDCG
        }
    }
    Fallback Off
}
