using System;
using System.Buffers.Binary;

namespace OpenCommonwealth.Services.Hlod;

public static class HlodHiZShader
{
    public const int PushConstantBytes = 16;

    public const string ComputeSource = """
        #version 450
        layout(local_size_x = 8, local_size_y = 8, local_size_z = 1) in;

        layout(push_constant, std430) uniform HiZPush {
            uint dst_w;
            uint dst_h;
            uint src_w;
            uint src_h;
        } pc;

        layout(set = 0, binding = 0) uniform sampler2D src_depth;
        layout(set = 0, binding = 1, r32f) uniform writeonly image2D dst_mip;

        void main() {
            uvec2 p = gl_GlobalInvocationID.xy;
            if (p.x >= pc.dst_w || p.y >= pc.dst_h) return;

            vec2 scale = vec2(float(pc.src_w), float(pc.src_h)) / vec2(float(pc.dst_w), float(pc.dst_h));
            ivec2 src_max = ivec2(int(pc.src_w), int(pc.src_h));
            ivec2 s0 = clamp(ivec2(floor(vec2(p) * scale)), ivec2(0), src_max - ivec2(1));
            ivec2 s1 = clamp(ivec2(ceil(vec2(p + uvec2(1u)) * scale)), s0 + ivec2(1), src_max);

            float farthest = 1.0;
            for (int y = s0.y; y < s1.y; y++) {
                for (int x = s0.x; x < s1.x; x++) {
                    float d = texelFetch(src_depth, ivec2(x, y), 0).r;
                    farthest = min(farthest, d);
                }
            }
            imageStore(dst_mip, ivec2(p), vec4(farthest, 0.0, 0.0, 0.0));
        }
        """;

    public static void WritePush(Span<byte> dst, uint dstW, uint dstH, uint srcW, uint srcH)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(0, 4), dstW);
        BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(4, 4), dstH);
        BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(8, 4), srcW);
        BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(12, 4), srcH);
    }
}


public static class HlodClusterCullShader
{
    public const int UniformBytes = 128;
    public const int IndirectCommandBytes = 20;
    public const int WorkgroupSize = 64;

    public const string ComputeSource = """
        #version 450
        layout(local_size_x = 64, local_size_y = 1, local_size_z = 1) in;

        struct ClusterNode {
            vec4 sphere;
            vec4 parent_sphere;
            vec4 cone;
            vec4 error_and_draw;
        };

        struct DrawIndexedIndirectCommand {
            uint index_count;
            uint instance_count;
            uint first_index;
            int vertex_offset;
            uint first_instance;
        };

        layout(set = 0, binding = 0, std140) uniform CullParams {
            vec4 cam_pos_and_proj;
            vec4 threshold_and_flags;
            vec4 planes[6];
        } params;

        layout(set = 0, binding = 1, std430) readonly buffer ClusterBuffer {
            ClusterNode nodes[];
        } clusters;

        layout(set = 0, binding = 2, std430) writeonly buffer IndirectBuffer {
            DrawIndexedIndirectCommand cmds[];
        } indirect_out;

        layout(set = 0, binding = 3, std430) buffer CountBuffer {
            uint draw_count;
        } counter;

        float projected_error_px(float world_err, vec4 sphere, vec3 cam, float proj_scale) {
            if (world_err <= 0.0 || proj_scale <= 0.0) return 0.0;
            if (world_err >= 3.0e38) return 3.4e38;
            float d = max(length(sphere.xyz - cam) - max(sphere.w, 0.0), 1e-4);
            return world_err * proj_scale / d;
        }

        bool frustum_visible(vec4 sphere) {
            for (int i = 0; i < 6; i++) {
                if (dot(params.planes[i].xyz, sphere.xyz) + params.planes[i].w < -sphere.w) {
                    return false;
                }
            }
            return true;
        }

        void main() {
            uint idx = gl_GlobalInvocationID.x;
            uint cluster_count = floatBitsToUint(params.threshold_and_flags.y);
            if (idx >= cluster_count) return;

            ClusterNode n = clusters.nodes[idx];
            vec3 cam = params.cam_pos_and_proj.xyz;
            float proj_scale = params.cam_pos_and_proj.w;
            float threshold_px = params.threshold_and_flags.x;
            bool backface_cull = params.threshold_and_flags.z > 0.5;
            bool frustum_cull = params.threshold_and_flags.w > 0.5;

            float self_px = projected_error_px(n.error_and_draw.x, n.sphere, cam, proj_scale);
            float parent_px = projected_error_px(n.error_and_draw.y, n.parent_sphere, cam, proj_scale);
            if (!(self_px <= threshold_px && parent_px > threshold_px)) return;

            if (frustum_cull && !frustum_visible(n.sphere)) return;

            if (backface_cull && n.cone.w < 1.0) {
                vec3 to_cluster = n.sphere.xyz - cam;
                float len = length(to_cluster);
                if (len > 1e-4 && dot(to_cluster, n.cone.xyz) >= n.cone.w * len + max(n.sphere.w, 0.0)) {
                    return;
                }
            }

            uint slot = atomicAdd(counter.draw_count, 1u);
            indirect_out.cmds[slot].index_count = floatBitsToUint(n.error_and_draw.w);
            indirect_out.cmds[slot].instance_count = 1u;
            indirect_out.cmds[slot].first_index = floatBitsToUint(n.error_and_draw.z);
            indirect_out.cmds[slot].vertex_offset = 0;
            indirect_out.cmds[slot].first_instance = idx;
        }
        """;

    public static byte[] PackUniforms(float camX, float camY, float camZ, float projectionScale,
                                      float thresholdPx, uint clusterCount, bool backfaceCull, bool frustumCull,
                                      ReadOnlySpan<float> sixPlanesRgba)
    {
        if (sixPlanesRgba.Length != 24) throw new ArgumentException("Expected 6 planes (24 floats).", nameof(sixPlanesRgba));
        var bytes = new byte[UniformBytes];
        var span = bytes.AsSpan();
        BinaryPrimitives.WriteSingleLittleEndian(span.Slice(0, 4), camX);
        BinaryPrimitives.WriteSingleLittleEndian(span.Slice(4, 4), camY);
        BinaryPrimitives.WriteSingleLittleEndian(span.Slice(8, 4), camZ);
        BinaryPrimitives.WriteSingleLittleEndian(span.Slice(12, 4), projectionScale);
        BinaryPrimitives.WriteSingleLittleEndian(span.Slice(16, 4), thresholdPx);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(20, 4), clusterCount);
        BinaryPrimitives.WriteSingleLittleEndian(span.Slice(24, 4), backfaceCull ? 1f : 0f);
        BinaryPrimitives.WriteSingleLittleEndian(span.Slice(28, 4), frustumCull ? 1f : 0f);
        for (int i = 0; i < 24; i++)
            BinaryPrimitives.WriteSingleLittleEndian(span.Slice(32 + i * 4, 4), sixPlanesRgba[i]);
        return bytes;
    }
}
