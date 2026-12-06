using System;
using System.Buffers.Binary;

namespace OpenCommonwealth.Services.Hlod;

public static class HlodClusterCompactorShader
{
    public const int FrameUniformBytes = 208;
    public const int PushConstantBytes = 32;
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

        layout(push_constant, std430) uniform TilePush {
            vec4 tile_origin_and_count;
            uvec4 surface_info;
        } pc;

        layout(set = 0, binding = 0, std140) uniform FrameCullParams {
            vec4 cam_pos_and_proj;
            vec4 threshold_and_flags;
            vec4 planes[6];
            mat4 prev_view_proj;
            vec4 hiz_params;
        } frame;

        layout(set = 0, binding = 1, std430) readonly buffer ClusterBuffer {
            ClusterNode nodes[];
        } clusters;

        layout(set = 0, binding = 2, std430) readonly buffer SourceIndices {
            uint words[];
        } src_idx;

        layout(set = 0, binding = 3, std430) writeonly buffer DestIndices {
            uint words[];
        } dst_idx;

        layout(set = 0, binding = 4, std430) buffer CommandBuffer {
            uint cmds[];
        } cmd_buf;

        layout(set = 0, binding = 5) uniform sampler2D hiz_pyramid;

        float projected_error_px(float world_err, vec4 sphere, vec3 cam, float proj_scale) {
            if (world_err <= 0.0 || proj_scale <= 0.0) return 0.0;
            if (world_err >= 3.0e38) return 3.4e38;
            float d = max(length(sphere.xyz - cam) - max(sphere.w, 0.0), 1e-4);
            return world_err * proj_scale / d;
        }

        bool frustum_visible(vec4 sphere) {
            for (int i = 0; i < 6; i++) {
                if (dot(frame.planes[i].xyz, sphere.xyz) + frame.planes[i].w < -sphere.w) {
                    return false;
                }
            }
            return true;
        }

        bool hiz_occluded(vec4 sphere, vec3 cam) {
            if (frame.hiz_params.w < 0.5) return false;
            vec3 to_center = sphere.xyz - cam;
            float dist = length(to_center);
            if (dist <= sphere.w + 2.0) return false;

            vec3 bmin = sphere.xyz - vec3(sphere.w);
            vec3 bmax = sphere.xyz + vec3(sphere.w);
            vec2 uv_min = vec2(1e30);
            vec2 uv_max = vec2(-1e30);
            float sphere_near_z = 0.0;
            for (int i = 0; i < 8; i++) {
                vec3 c = vec3(
                    (i & 1) != 0 ? bmax.x : bmin.x,
                    (i & 2) != 0 ? bmax.y : bmin.y,
                    (i & 4) != 0 ? bmax.z : bmin.z);
                vec4 clip = frame.prev_view_proj * vec4(c, 1.0);
                if (clip.w <= 1e-4) return false;
                vec2 uv = (clip.xy / clip.w) * 0.5 + 0.5;
                uv_min = min(uv_min, uv);
                uv_max = max(uv_max, uv);
                sphere_near_z = max(sphere_near_z, clip.z / clip.w);
            }
            if (uv_max.x < 0.0 || uv_min.x > 1.0 || uv_max.y < 0.0 || uv_min.y > 1.0) return false;
            uv_min = clamp(uv_min, vec2(0.0), vec2(1.0));
            uv_max = clamp(uv_max, vec2(0.0), vec2(1.0));
            vec2 span_px = (uv_max - uv_min) * frame.hiz_params.xy;
            float max_span = max(span_px.x, span_px.y);
            float mip = clamp(ceil(log2(max(max_span, 1.0))), 0.0, frame.hiz_params.z);

            float d0 = textureLod(hiz_pyramid, vec2(uv_min.x, uv_min.y), mip).r;
            float d1 = textureLod(hiz_pyramid, vec2(uv_max.x, uv_min.y), mip).r;
            float d2 = textureLod(hiz_pyramid, vec2(uv_min.x, uv_max.y), mip).r;
            float d3 = textureLod(hiz_pyramid, vec2(uv_max.x, uv_max.y), mip).r;
            float occluder_farthest = min(min(d0, d1), min(d2, d3));
            return sphere_near_z < occluder_farthest;
        }

        void main() {
            uint idx = gl_GlobalInvocationID.x;
            uint cluster_count = floatBitsToUint(pc.tile_origin_and_count.w);
            if (idx >= cluster_count) return;

            ClusterNode n = clusters.nodes[idx];
            vec3 origin = pc.tile_origin_and_count.xyz;
            vec4 world_sphere = vec4(n.sphere.xyz + origin, n.sphere.w);
            vec4 world_parent = vec4(n.parent_sphere.xyz + origin, n.parent_sphere.w);

            vec3 cam = frame.cam_pos_and_proj.xyz;
            float proj_scale = frame.cam_pos_and_proj.w;
            float threshold_px = frame.threshold_and_flags.x;
            bool backface_cull = frame.threshold_and_flags.z > 0.5;
            bool frustum_cull = frame.threshold_and_flags.w > 0.5;

            float self_px = projected_error_px(n.error_and_draw.x, world_sphere, cam, proj_scale);
            float parent_px = projected_error_px(n.error_and_draw.y, world_parent, cam, proj_scale);
            if (!(self_px <= threshold_px && parent_px > threshold_px)) return;

            if (frustum_cull && !frustum_visible(world_sphere)) return;

            if (backface_cull && n.cone.w < 1.0) {
                vec3 to_cluster = world_sphere.xyz - cam;
                float len = length(to_cluster);
                if (len > 1e-4 && dot(to_cluster, n.cone.xyz) >= n.cone.w * len + max(world_sphere.w, 0.0)) {
                    return;
                }
            }

            if (hiz_occluded(world_sphere, cam)) return;

            uint first_index = floatBitsToUint(n.error_and_draw.z);
            uint index_count = floatBitsToUint(n.error_and_draw.w);
            uint cmd_base = pc.surface_info.x;
            uint dst_first = atomicAdd(cmd_buf.cmds[cmd_base], index_count);

            if (pc.surface_info.y != 0u) {
                uint src_w = first_index >> 1u;
                uint dst_w = dst_first >> 1u;
                uint w_cnt = index_count >> 1u;
                for (uint i = 0u; i < w_cnt; i++) {
                    dst_idx.words[dst_w + i] = src_idx.words[src_w + i];
                }
            } else {
                for (uint i = 0u; i < index_count; i++) {
                    dst_idx.words[dst_first + i] = src_idx.words[first_index + i];
                }
            }
        }
        """;

    public static byte[] PackFrameUniforms(float camX, float camY, float camZ, float projectionScale,
                                           float thresholdPx, bool backfaceCull, bool frustumCull,
                                           ReadOnlySpan<float> sixPlanesRgba,
                                           ReadOnlySpan<float> prevViewProjColMajor16 = default,
                                           float hizW = 0f, float hizH = 0f, float hizMaxMip = 0f, bool hizEnabled = false)
    {
        var bytes = new byte[FrameUniformBytes];
        var head = HlodClusterCullShader.PackUniforms(camX, camY, camZ, projectionScale, thresholdPx, 0u,
                                                      backfaceCull, frustumCull, sixPlanesRgba);
        Buffer.BlockCopy(head, 0, bytes, 0, head.Length);
        var span = bytes.AsSpan();
        if (prevViewProjColMajor16.Length == 16)
        {
            for (int i = 0; i < 16; i++)
                BinaryPrimitives.WriteSingleLittleEndian(span.Slice(128 + i * 4, 4), prevViewProjColMajor16[i]);
        }
        BinaryPrimitives.WriteSingleLittleEndian(span.Slice(192, 4), hizW);
        BinaryPrimitives.WriteSingleLittleEndian(span.Slice(196, 4), hizH);
        BinaryPrimitives.WriteSingleLittleEndian(span.Slice(200, 4), hizMaxMip);
        BinaryPrimitives.WriteSingleLittleEndian(span.Slice(204, 4), hizEnabled ? 1f : 0f);
        return bytes;
    }

    public static void WritePushConstants(Span<byte> dst, float originX, float originY, float originZ,
                                          uint clusterCount, uint surfaceIndex, bool index16)
    {
        if (dst.Length < PushConstantBytes) throw new ArgumentException("Push constant buffer too small.", nameof(dst));
        BinaryPrimitives.WriteSingleLittleEndian(dst.Slice(0, 4), originX);
        BinaryPrimitives.WriteSingleLittleEndian(dst.Slice(4, 4), originY);
        BinaryPrimitives.WriteSingleLittleEndian(dst.Slice(8, 4), originZ);
        BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(12, 4), clusterCount);
        BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(16, 4), surfaceIndex * 5u);
        BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(20, 4), index16 ? 1u : 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(24, 4), 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(28, 4), 0u);
    }
}
