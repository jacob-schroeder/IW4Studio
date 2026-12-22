#include "compilerfp.h"
#include "compilervp.h"
#include "fpparser.h"
#include "vpparser.h"
#include <unordered_map>
#include <new>

namespace {
static_assert(sizeof(rsxVertexProgram) == 36 && sizeof(rsxFragmentProgram) == 48,
              "RSX header layout");
static_assert(sizeof(rsxProgramAttrib) == 12 && sizeof(rsxProgramConst) == 28 &&
              sizeof(rsxFragmentProgramRelocation) == 8, "RSX record layout");

u16 be16(u32 n) {
    const u8 data[] = {u8(n >> 8), u8(n)};
    u16 bits;
    memcpy(&bits, data, sizeof bits);
    return bits;
}

u32 be32(u32 n) {
    const u8 data[] = {u8(n >> 24), u8(n >> 16), u8(n >> 8), u8(n)};
    u32 bits;
    memcpy(&bits, data, sizeof bits);
    return bits;
}

void resolve(CCompilerVP& shader) {
    auto code = shader.GetInstructions();
    for (auto ref : shader.GetBranchRelocations()) {
        auto& w = code[ref.location].data;
        w[2] = (w[2] & ~NV40_VP_INST_IADDRH_MASK) | ((ref.target >> 3) & NV40_VP_INST_IADDRH_MASK);
        w[3] = (w[3] & ~NV40_VP_INST_IADDRL_MASK) | (ref.target << NV40_VP_INST_IADDRL_SHIFT);
    }
    for (auto ref : shader.GetConstRelocations()) {
        auto& word = code[ref.location].data[1];
        word = (word & ~NV40_VP_INST_CONST_SRC_MASK) | (ref.target << NV40_VP_INST_CONST_SRC_SHIFT);
    }
}

struct Table {
    std::vector<u32> offsets;
    u32 address = 0;
};

class Binary {
    std::vector<u8> bytes;
    std::unordered_map<s32, Table> tables;

    u32 position() const { return u32(bytes.size()); }

    u8 *extend(size_t n) {
        u32 start = position();
        if (n > 2097152u - start)
            throw std::runtime_error("RSX program exceeds the supported binary size.");
        bytes.resize(start + n);
        return bytes.data() + start;
    }

    template<class T> void emit(const T& record) {
        memcpy(extend(sizeof record), &record, sizeof record);
    }

    void offsetTables(const std::list<param>& params) {
        for (const auto& p : params) {
            if (!p.is_const || p.is_internal) continue;
            for (int i = 0; i < p.count; ++i) {
                auto match = tables.find(s32(u32(p.index) + i));
                if (match == tables.end()) {
                    emit(u32(0));
                    continue;
                }
                // Repeated bindings share the last emitted table for that register.
                Table& t = match->second;
                t.address = position();
                emit(be32(u32(t.offsets.size())));
                for (u32 offset : t.offsets) emit(offset);
            }
        }
    }

    u32 constants(std::list<param>& params, bool fragment) {
        u32 total = 0;
        for (auto& p : params) {
            if (!p.is_const || (fragment && p.is_internal)) continue;
            p.user = position();
            total += p.count;
            if (total > UINT16_MAX)
                throw std::runtime_error("Too many RSX constant records.");
            for (int i = 0; i < p.count; ++i) {
                rsxProgramConst row{};
                if (i == 0) {
                    row.type = p.type;
                    row.count = u8(p.count);
                    row.is_internal = p.is_internal;
                }
                u32 index = u32(p.index) + i;
                if (fragment) {
                    auto match = tables.find(s32(index));
                    index = match == tables.end() ? UINT32_MAX : match->second.address;
                }
                // Legacy vertex records sign-extend the high byte during the endian swap.
#ifndef __BIG_ENDIAN__
                if (!fragment && (index >> 31)) index |= 0x00ffffff;
#endif
                row.index = be32(index);
                for (int k = 0; k < 4; ++k) {
                    u32 value;
                    memcpy(&value, &p.values[i][k], sizeof value);
                    row.values[k].u = be32(value);
                }
                emit(row);
            }
        }
        return total;
    }

    template<class Header, class Compiler>
    void finish(Header header, Compiler& shader, std::list<param> params, bool fragment) {
        header.num_regs = be16(shader.GetNumRegs());
        header.input_mask = be32(shader.GetInputMask());
        header.attr_off = be32(position());
        u32 attributes = 0;
        for (auto& p : params) {
            if (p.is_const) continue;
            p.user = position();
            emit(rsxProgramAttrib{0, be32(p.index), p.type, {}});
            ++attributes;
        }
        header.num_attr = be16(attributes);
        if (fragment) offsetTables(params);
        header.const_off = be32(position());
        header.num_const = be16(constants(params, fragment));
        for (const auto& p : params) {
            if (p.is_internal || p.name.empty()) continue;
            u32 address = be32(position());
            memcpy(bytes.data() + p.user, &address, sizeof address);
            size_t n = p.name.size() + 1;
            memcpy(extend(n), p.name.c_str(), n);
        }

        extend((-position()) & 15u);
        header.ucode_off = be32(position());
        int count = shader.GetInstructionCount();
        header.num_insn = be16(count);
        memcpy(bytes.data(), &header, sizeof header);
        auto code = shader.GetInstructions();
        u8 *out = extend(size_t(count) * 16);
        for (int i = 0; i < count; ++i) {
            for (u32 word : code[i].data) {
                // Fragment instructions store the low halfword first.
                u32 encoded = be32(fragment ? (word << 16) | (word >> 16) : word);
                memcpy(out, &encoded, 4);
                out += 4;
            }
        }
    }

public:
    void vertex(const char *assembly) {
        CVPParser parser;
        CCompilerVP shader;
        parser.Parse(assembly);
        shader.Compile(&parser);
        resolve(shader);

        rsxVertexProgram header{};
        extend(sizeof header);
        header.magic = be16(0x5650);
        header.output_mask = be32(shader.GetOutputMask());
        finish(header, shader, parser.GetParameters(), false);
    }

    void fragment(const char *assembly) {
        CFPParser parser;
        CCompilerFP shader;
        parser.Parse(assembly);
        shader.Compile(&parser);

        rsxFragmentProgram header{};
        extend(sizeof header);
        header.magic = be16(0x4650);
        header.fp_control = be32(shader.GetFPControl());
        header.texcoords = be16(shader.GetTexcoords());
        header.texcoord2D = be16(shader.GetTexcoord2D());
        header.texcoord3D = be16(shader.GetTexcoord3D());
        header.reloc_off = be32(position());
        auto refs = shader.GetConstRelocations();
        header.reloc_count = be32(u32(refs.size()));
        for (auto ref : refs) {
            u32 offset = be32(16 * ref.offset);
            emit(rsxFragmentProgramRelocation{be32(ref.index), offset});
            tables[ref.index].offsets.push_back(offset);
        }
        finish(header, shader, parser.GetParameters(), true);
    }

    void publish(void **output, size_t *length) const {
        void *result = malloc(bytes.size());
        if (!result) throw std::bad_alloc();
        *output = memcpy(result, bytes.data(), bytes.size());
        *length = bytes.size();
    }
};

int failure(char **error, const char *reason) noexcept {
    if (error) {
        size_t n = strlen(reason) + 1;
        char *text = static_cast<char *>(malloc(n));
        if (text) memcpy(text, reason, n);
        *error = text;
    }
    return 1;
}
}

#ifdef _WIN32
#define RSX_API __declspec(dllexport)
#else
#define RSX_API __attribute__((visibility("default")))
#endif

extern "C" RSX_API int iw4_assemble_rsx(const char *assembly, int pixel, void **output,
                                        size_t *length, char **error) noexcept {
    if (length) *length = 0;
    if (output) *output = nullptr;
    if (error) *error = nullptr;
    if (!assembly || !length || !output || !error || unsigned(pixel) > 1)
        return failure(error, "Invalid RSX assembler argument.");
    try {
        Binary binary;
        if (pixel) binary.fragment(assembly);
        else binary.vertex(assembly);
        binary.publish(output, length);
        return 0;
    } catch (const std::exception& e) {
        return failure(error, e.what());
    } catch (...) {
        return failure(error, "Unknown RSX assembler failure.");
    }
}
