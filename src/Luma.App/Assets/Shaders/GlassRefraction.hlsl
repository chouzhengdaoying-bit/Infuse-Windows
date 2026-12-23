// Seven wavelength samples in one D2D pass, with premultiplied energy conserved.
#define D2D_INPUT_COUNT 2
#define D2D_INPUT0_COMPLEX
#define D2D_INPUT1_SIMPLE
#include "d2d1effecthelpers.hlsli"
float amount;
float spread;
D2D_PS_ENTRY(main)
{
    float2 normal = D2DGetInput(1).rg - 0.5;
    float4 c0 = D2DSampleInputAtOffset(0, normal * max(0, amount - spread * 0.657483));
    float4 c1 = D2DSampleInputAtOffset(0, normal * max(0, amount - spread * 0.446673));
    float4 c2 = D2DSampleInputAtOffset(0, normal * max(0, amount - spread * 0.259131));
    float4 c3 = D2DSampleInputAtOffset(0, normal * max(0, amount));
    float4 c4 = D2DSampleInputAtOffset(0, normal * max(0, amount + spread * 0.364603));
    float4 c5 = D2DSampleInputAtOffset(0, normal * max(0, amount + spread * 0.762932));
    float4 c6 = D2DSampleInputAtOffset(0, normal * max(0, amount + spread * 1.342517));
    return float4((c0.r + c1.r + c2.r + 0.2 * c3.r + 0.65 * c6.r) / 3.85,
                  (0.2 * c1.g + c2.g + c3.g + c4.g + 0.3 * c5.g) / 3.5,
                  (0.6 * c4.b + c5.b + c6.b) / 2.6,
                  (c0.a + c1.a + c2.a + c3.a + c4.a + c5.a + c6.a) / 7);
}
