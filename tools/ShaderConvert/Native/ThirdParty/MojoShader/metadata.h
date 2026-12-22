static void release_type(MOJOSHADER_free f, void *d, MOJOSHADER_symbolTypeInfo *type)
{
    unsigned n = type->member_count;
    while (n) {
        MOJOSHADER_symbolStructMember *m = type->members + --n;
        release_type(f,d,&m->info);
        f((void *)m->name,d);
    }
    f(type->members,d);
}

static void free_symbols(MOJOSHADER_free f, void *d, MOJOSHADER_symbol *s, int n)
{
    if (!s) return;
    while (n > 0) {
        release_type(f,d,&s[--n].info);
        f((void *)s[n].name,d);
    }
    f(s,d);
}

void MOJOSHADER_freePreshader(const MOJOSHADER_preshader *p)
{
    if (!p) return;
    MOJOSHADER_free f = p->free ? p->free : MOJOSHADER_internal_free;
    void *d = p->malloc_data;
    for (unsigned i=0; i<p->instruction_count; ++i) {
        MOJOSHADER_preshaderInstruction *ins = p->instructions+i;
        for (unsigned j=0; j<ins->operand_count; ++j)
            f(ins->operands[j].array_registers,d);
    }
    free_symbols(f,d,p->symbols,p->symbol_count);
    f(p->instructions,d);
    f(p->literals,d);
    f(p->registers,d);
    f((void *)p,d);
}

static void *cleared(Context *c, size_t bytes)
{
    void *a = Malloc(c,bytes);
    if (a) memset(a,0,bytes);
    return a;
}

static unsigned le16(const uint8 *p) { return p[0] | (p[1]<<8); }
static uint32 le32(const void *src)
{
    const uint8 *p = (const uint8 *)src;
    return le16(p) | (le16(p+2)<<16);
}

typedef struct {
    const uint8 *base;
    unsigned bytes, readable;
    Context *c;
} SymbolTable;

static const char *table_string(SymbolTable t, unsigned off)
{
    if (off >= t.readable || !memchr(t.base+off,0,t.readable-off)) return NULL;
    return (const char *)t.base+off;
}

static int read_type(SymbolTable t, unsigned offset, MOJOSHADER_symbolTypeInfo *out, int level)
{
    if (offset > t.readable-16) return 0;
    const uint8 *p = t.base+offset;
    unsigned cls = le16(p), kind = le16(p+2);
    if (cls >= MOJOSHADER_SYMCLASS_TOTAL) {
        failf(t.c,"Unknown parameter class (0x%X)",cls);
        cls = MOJOSHADER_SYMCLASS_SCALAR;
    }
    if (kind >= MOJOSHADER_SYMTYPE_TOTAL) {
        failf(t.c,"Unknown parameter type (0x%X)",kind);
        kind = MOJOSHADER_SYMTYPE_INT;
    }
    out->parameter_class = (MOJOSHADER_symbolClass)cls;
    out->parameter_type = (MOJOSHADER_symbolType)kind;
    out->rows = le16(p+4);
    out->columns = le16(p+6);
    out->elements = le16(p+8);
    unsigned n = le16(p+10), members = le16(p+12);
    if (offset+16+8*n >= t.bytes) return 0;
    if (!n) return 1;
    if (level > 300) {
        fail(t.c,"Possible infinite loop in CTAB structure.");
        return 0;
    }
    if (members+n*8 > t.readable) return 0;
    out->members = (MOJOSHADER_symbolStructMember *)cleared(t.c,n*sizeof *out->members);
    if (!out->members) return 0;
    for (p=t.base+members; out->member_count<n; p+=8) {
        const char *name = table_string(t,le32(p));
        if (!name) return 0;
        MOJOSHADER_symbolStructMember *m = out->members + out->member_count++;
        m->name = StrDup(t.c,name);
        if (!m->name || !read_type(t,le32(p+4),&m->info,level+1)) return 0;
    }
    return 1;
}

static const char *read_symbols(Context *c, CtabData *out, const uint32 *id,
                                unsigned words, uint32 version, int trailing)
{
    static const char corrupt[] = "Shader has corrupt CTAB data";
    if (out->have_ctab) return "Shader has multiple CTAB sections";
    out->have_ctab = 1;
    if (words < 8) return "Truncated CTAB data";
    // CTAB sizes include the tag, offsets are relative to the following word.
    SymbolTable t = {(const uint8 *)(id+1),4*words,4*(words-1+trailing),c};
    const uint8 *p = t.base;
    unsigned n = le32(p+12), pos = le32(p+16);
    if (le32(p)!=CTAB_SIZE || le32(p+8)!=version || le32(p+4)>=t.bytes ||
        pos>=t.bytes || n>1000000 || (n && pos+n*CINFO_SIZE>t.readable) ||
        !table_string(t,le32(p+24))) return corrupt;
    if (!n) return NULL;
    out->symbols = (MOJOSHADER_symbol *)cleared(c,n*sizeof *out->symbols);
    if (!out->symbols) return NULL;
    for (p=t.base+pos; n--; p+=CINFO_SIZE) {
        unsigned set = le16(p+4), index = le16(p+6), count = le16(p+8);
        const char *name = table_string(t,le32(p));
        if (!name || le32(p+16)>=t.bytes || set>3) return corrupt;
        if (out==&c->ctab && set!=3) {
            VariableList *v = (VariableList *)Malloc(c,sizeof *v);
            if (!v) return NULL;
            VariableList entry = {(MOJOSHADER_uniformType)(2-set),(int)index,(int)count,NULL,0,-1,c->variables};
            *v = entry;
            c->variables = v;
        }
        MOJOSHADER_symbol *s = out->symbols + out->symbol_count++;
        s->name = StrDup(c,name);
        if (!s->name) return NULL;
        s->register_set = (MOJOSHADER_symbolRegisterSet)set;
        s->register_index = index;
        s->register_count = count;
        if (!read_type(t,le32(p+12),&s->info,0)) return corrupt;
    }
    return NULL;
}

static int comment_words(Context *c, uint32 token)
{
    if ((token & 65535)!=0xfffe) return -1;
    if (token>>31) fail(c,"comment token high bit must be zero.");
    return token>>16;
}

#ifdef MOJOSHADER_EFFECT_SUPPORT
typedef struct { const uint32 *data; unsigned len; } FXBlock;

static const char *decode_fx(Context *c, FXBlock code, const uint32 *map)
{
    static const char invalid[] = "Bogus preshader FXLC block.";
    static const uint16 codes[] = {
        0x1000,0x1010,0x1030,0x1040,0x1050,0x1060,0x1070,0x1080,0x1090,0x10a0,0x10b0,0x10c0,
        0x2000,0x2010,0x2020,0x2030,0x2040,0x2050,0x2060,0x2080,0x3000,0x3010,0x5000,0x5020,
        0xa000,0xa010,0xa020,0xa030,0xa040,0xa050,0xa060,0xa080,0xd000,0xd020
    };
    MOJOSHADER_preshader *p = c->preshader;
    if (code.len<2) return invalid;
    unsigned count = le32(code.data+1);
    if (count>(code.len-2)/2) return invalid;
    const uint32 *cur = code.data+2, *end = code.data+code.len;
    p->instructions = (MOJOSHADER_preshaderInstruction *)cleared(c,count*sizeof *p->instructions);
    if (!p->instructions) return NULL;
    for (; count; --count) {
        if (end-cur<2) return invalid;
        MOJOSHADER_preshaderInstruction *ins = p->instructions+p->instruction_count++;
        unsigned token = le32(cur), inputs = le32(cur+1);
        cur+=2;
        unsigned op=0;
        while (op<STATICARRAYLEN(codes) && codes[op]!=(token>>16)) ++op;
        if (op==STATICARRAYLEN(codes)) fail(c,"Unknown preshader opcode.");
        else ins->opcode = (MOJOSHADER_preshaderOpcode)(op+1);
        ins->element_count = token&255;
        if (inputs>=4 || (end-cur)/3<inputs+1) return invalid;
        for (; ins->operand_count<=inputs; ++ins->operand_count) {
            if (end-cur<3) return invalid;
            MOJOSHADER_preshaderOperand *arg = ins->operands+ins->operand_count;
            unsigned arrays = le32(cur), kind = le32(cur+1), v = le32(cur+2), i;
            arg->index = v;
            cur+=3;
            switch (kind) {
            case 1:
                arg->type = MOJOSHADER_PRESHADEROPERAND_LITERAL;
                if (v>p->literal_count) fail(c,"Bogus preshader literal index.");
                break;
            case 2:
                arg->type = MOJOSHADER_PRESHADEROPERAND_INPUT;
                for (i=0; i<p->symbol_count; ++i) {
                    MOJOSHADER_symbol *s = p->symbols+i;
                    if (v/4-s->register_index<s->register_count) break;
                }
                if (i==p->symbol_count) {
                    fail(c,"Bogus preshader input index.");
                    break;
                }
                if (!arrays) break;
                if (arrays>(end-cur)/2) return invalid;
                arg->array_registers = (unsigned *)Malloc(c,arrays*sizeof(unsigned));
                if (!arg->array_registers) return NULL;
                arg->array_register_count = arrays;
                for (i=0; i<arrays; ++i,cur+=2)
                    arg->array_registers[i] = le32(cur+1)>>2;
                break;
            case 4:
                arg->type = MOJOSHADER_PRESHADEROPERAND_OUTPUT;
                if (map) {
                    for (i=0; i<le32(map+7); ++i)
                        if (v/4-le32(map+8+i*2)<le32(map+9+i*2)) break;
                    if (i==le32(map+7)) fail(c,"Bogus preshader output index.");
                }
                break;
            case 7:
                arg->type = MOJOSHADER_PRESHADEROPERAND_TEMP;
                if (p->temp_count<=v) p->temp_count = v+1;
                break;
            default: return invalid;
            }
        }
    }
    p->temp_count = (p->temp_count+3)&~3u;
    for (unsigned i=0; i<p->symbol_count; ++i) {
        MOJOSHADER_symbol *s = p->symbols+i;
        unsigned endreg = s->register_index+s->register_count;
        if (endreg>p->register_count) p->register_count = endreg;
    }
    if (p->register_count)
        p->registers = (float *)cleared(c,p->register_count*4*sizeof(float));
    return NULL;
}
#endif

static const char *read_fx(Context *c, const uint32 *src, unsigned size, int embedded)
{
#ifndef MOJOSHADER_EFFECT_SUPPORT
    (void)c; (void)src; (void)size; (void)embedded;
    return "Preshader found, but effect support is disabled!";
#else
    static const uint32 tags[] = {CTAB_ID,FXLC_ID,CLIT_ID,PRSI_ID};
    FXBlock blocks[4] = {{0}};
    if (c->have_preshader) return "Bogus preshader data.";
    c->have_preshader = 1;
    if (!size || le32(src)-0x46580200u>1) return "Unsupported preshader version.";
    for (unsigned at=1; at<size-embedded;) {
        uint32 tok = le32(src+at);
        ++at;
        if (tok==0xffff) break;
        int len = comment_words(c,tok);
        if (len<0 || (unsigned)len>size-at) return "Bogus preshader data.";
        if (!len) continue;
        unsigned i=0;
        while (i<4 && tags[i]!=le32(src+at)) ++i;
        if (i==4) return "Bogus preshader section.";
        if (blocks[i].data) {
            failf(c,"Multiple %.4s preshader blocks.",(const char *)(src+at));
            return NULL;
        }
        blocks[i].data = src+at;
        blocks[i].len = len;
        at+=len;
    }
    if (!blocks[0].data) return "No CTAB block in preshader.";
    if (!blocks[1].data) return "No FXLC block in preshader.";
    FXBlock lit = blocks[2], map = blocks[3];
    if (!lit.data) return "No CLIT block in preshader.";
    MOJOSHADER_preshader *p = (MOJOSHADER_preshader *)cleared(c,sizeof *p);
    if (!p) return NULL;
    c->preshader = p;
    p->malloc = c->malloc;
    p->free = c->free;
    p->malloc_data = c->malloc_data;
    if (lit.len<2 || le32(lit.data+1)>(lit.len-2)/2) return "Bogus CLIT block in preshader.";
    p->literal_count = le32(lit.data+1);
    if (p->literal_count) {
        size_t bytes = sizeof(double)*p->literal_count;
        p->literals = (double *)Malloc(c,bytes);
        if (!p->literals) return NULL;
        memcpy(p->literals,lit.data+2,bytes);
    }
    if (map.data && (map.len<10 || le32(map.data+7)>(map.len-10)/2))
        return "Bogus preshader PRSI data";
    CtabData tab = {0};
    const char *error = read_symbols(c,&tab,blocks[0].data,blocks[0].len,le32(src),
                                     blocks[0].data-src+blocks[0].len<size);
    p->symbols = tab.symbols;
    p->symbol_count = tab.symbol_count;
    if (error) fail(c,error);
    if (c->out_of_memory) return NULL;
    return decode_fx(c,blocks[1],map.data);
#endif
}

const MOJOSHADER_preshader *MOJOSHADER_parsePreshader(const unsigned char *buf,
    const unsigned len, MOJOSHADER_malloc m, MOJOSHADER_free f, void *d)
{
    Context c = {0};
    c.malloc = m ? m : MOJOSHADER_internal_malloc;
    c.free = f ? f : MOJOSHADER_internal_free;
    c.malloc_data = d;
    if (!buf || !c.malloc || !c.free) return NULL;
    c.errors = errorlist_create(MallocBridge,FreeBridge,&c);
    if (!c.errors) return NULL;
    const char *error = read_fx(&c,(const uint32 *)buf,len ? len/4 : UINT32_MAX,0);
    errorlist_destroy(c.errors);
    if (!error && !isfail(&c)) return c.preshader;
    MOJOSHADER_freePreshader(c.preshader);
    return NULL;
}

static int parse_comment(Context *c)
{
    const uint32 *p = c->tokens;
    int n = comment_words(c,le32(p));
    if (n>=2 && (uint32)n<c->tokencount) {
        const char *error = NULL;
        switch (le32(p+1)) {
        case PRES_ID: error = read_fx(c,p+2,n-1,1); break;
        case CTAB_ID: error = read_symbols(c,&c->ctab,p+1,n,c->version_token,(uint32)n+1<c->tokencount); break;
        }
        if (error) fail(c,error);
    }
    return n+1;
}
