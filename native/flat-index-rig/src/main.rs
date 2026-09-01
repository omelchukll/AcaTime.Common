// flat-index-rig: мовний бенчмарк-стенд (Rust vs C# на ІДЕНТИЧНОМУ плоскому
// layout). Нуль небезпечного коду, нуль залежностей, нуль FFI — окремі
// процеси, спільні байти (genome.bin / queries.bin), байт-в-байт перевірка
// відповідей. Питання стенда: "та сама плоска структура — яка дельта мови?"

use std::collections::{HashMap, HashSet};
use std::env;
use std::fs;
use std::time::Instant;

const MAGIC: u32 = 0x4752464c; // "LFRG"
const VERSION: u32 = 1;
const NONE: u32 = u32::MAX;

const SLOTS: usize = 7485;
const DAYS: usize = 60;
const PAIRS: usize = 7;
const TEACHERS: usize = 200;
const GROUPS: usize = 80;
const QUERIES: usize = 200_000;
const REPEATS: usize = 30;

// ---------- PRNG (тільки для gen; C# читає ті самі ФАЙЛИ, паритет не потрібен)

struct Xorshift(u64);
impl Xorshift {
    fn new(seed: u64) -> Self {
        Xorshift(seed | 1)
    }
    fn next_u64(&mut self) -> u64 {
        let mut x = self.0;
        x ^= x << 13;
        x ^= x >> 7;
        x ^= x << 17;
        self.0 = x;
        x
    }
    fn below(&mut self, n: u64) -> u64 {
        self.next_u64() % n
    }
}

// ---------- records

#[derive(Clone, Copy, Debug)]
struct SlotRec {
    teacher: u32,
    groups: [u32; 2], // [g, NONE] або [g0, g1]
    day: u16,
    pair: u8,
}

#[derive(Clone, Copy, Debug)]
struct QueryRec {
    kind: u8, // 0=teacher 1=group 2=composite
    teacher: u32,
    groups: [u32; 2],
    day: u16,
    pair: u8,
}

// genome.bin: magic,version,slots,days,pairs,teachers,groups (u32 LE ×7)
// потім на слот 20 байт: teacher u32, gcount u32, g0 u32, g1 u32, day u16, pair u8, pad u8
// queries.bin: magic,version,queries,pairs (u32 ×4)
// потім на запит 20 байт: kind u8, gcount u8, pad u16, teacher u32, g0 u32, g1 u32, day u16, pair u8, pad u8

fn put_u32(buf: &mut Vec<u8>, v: u32) {
    buf.extend_from_slice(&v.to_le_bytes());
}

fn gen(out_genome: &str, out_queries: &str) {
    let mut rng = Xorshift::new(0xACA1_1E5C);
    let mut g = Vec::with_capacity(28 + SLOTS * 20);
    put_u32(&mut g, MAGIC);
    put_u32(&mut g, VERSION);
    put_u32(&mut g, SLOTS as u32);
    put_u32(&mut g, DAYS as u32);
    put_u32(&mut g, PAIRS as u32);
    put_u32(&mut g, TEACHERS as u32);
    put_u32(&mut g, GROUPS as u32);

    // реалістичний геном: без конфліктів teacher/group у (day,pair) — greedy з ретраями
    let mut t_occ: HashSet<u32> = HashSet::new();
    let mut g_occ: HashSet<u32> = HashSet::new();
    let mut slots = Vec::with_capacity(SLOTS);
    while slots.len() < SLOTS {
        let day = rng.below(DAYS as u64) as u16;
        let pair = rng.below(PAIRS as u64) as u8;
        let teacher = rng.below(TEACHERS as u64) as u32;
        let ngroups = 1 + rng.below(2) as usize;
        let mut groups = [NONE, NONE];
        let mut ok = true;
        let code = day as u32 * PAIRS as u32 + pair as u32;
        if t_occ.contains(&((teacher << 16) | code)) {
            ok = false;
        }
        if ok {
            for gi in 0..ngroups {
                let gid = rng.below(GROUPS as u64) as u32;
                if g_occ.contains(&((gid << 16) | code)) {
                    ok = false;
                    break;
                }
                groups[gi] = gid;
            }
        }
        if !ok {
            continue; // ретрай (грубий greedy; колізії рідкі при 7485/(60*7*280))
        }
        t_occ.insert((teacher << 16) | code);
        for &gid in groups.iter().take(ngroups) {
            g_occ.insert((gid << 16) | code);
        }
        slots.push(SlotRec { teacher, groups, day, pair });
    }
    for s in &slots {
        put_u32(&mut g, s.teacher);
        let gc = if s.groups[1] == NONE { 1 } else { 2 };
        put_u32(&mut g, gc as u32);
        put_u32(&mut g, s.groups[0]);
        put_u32(&mut g, s.groups[1]);
        g.extend_from_slice(&s.day.to_le_bytes());
        g.push(s.pair);
        g.push(0);
    }
    fs::write(out_genome, &g).unwrap();

    // queries: 40% teacher, 40% group, 20% composite; половина "зайнято"
    // (семпл із генома), половина випадково (переважно вільно)
    let mut q = Vec::with_capacity(16 + QUERIES * 20);
    put_u32(&mut q, MAGIC);
    put_u32(&mut q, VERSION);
    put_u32(&mut q, QUERIES as u32);
    put_u32(&mut q, PAIRS as u32);
    for i in 0..QUERIES {
        let kind = match i % 5 {
            0 | 2 => 0u8,
            1 | 3 => 1u8,
            _ => 2u8,
        };
        let occupied = rng.below(2) == 0;
        let (mut teacher, groups, day, pair);
        if occupied {
            let s = &slots[rng.below(SLOTS as u64) as usize];
            teacher = s.teacher;
            groups = s.groups;
            day = s.day;
            pair = s.pair;
            if kind == 1 {
                // group-запит на зайнятість: беремо групу слота
                teacher = NONE;
            }
        } else {
            teacher = rng.below(TEACHERS as u64) as u32;
            groups = [rng.below(GROUPS as u64) as u32, NONE];
            day = rng.below(DAYS as u64) as u16;
            pair = rng.below(PAIRS as u64) as u8;
        }
        let gc = if groups[1] == NONE { 1 } else { 2 };
        q.push(kind);
        q.push(gc as u8);
        q.extend_from_slice(&0u16.to_le_bytes());
        put_u32(&mut q, teacher);
        put_u32(&mut q, groups[0]);
        put_u32(&mut q, groups[1]);
        q.extend_from_slice(&day.to_le_bytes());
        q.push(pair);
        q.push(0);
    }
    fs::write(out_queries, &q).unwrap();
    println!("GEN slots={} queries={} -> {} {}", SLOTS, QUERIES, out_genome, out_queries);
}

fn get_u32(b: &[u8], off: usize) -> u32 {
    u32::from_le_bytes([b[off], b[off + 1], b[off + 2], b[off + 3]])
}

fn get_u16(b: &[u8], off: usize) -> u16 {
    u16::from_le_bytes([b[off], b[off + 1]])
}

// ---------- indexes

struct FlatIndex {
    words: usize,
    tbits: Vec<u64>, // teacher × words
    gbits: Vec<u64>, // group × words
}

impl FlatIndex {
    fn build(hdr_teachers: usize, hdr_groups: usize, codes_max: usize, slots: &[SlotRec]) -> Self {
        let words = (codes_max + 63) / 64;
        let mut idx = FlatIndex {
            words,
            tbits: vec![0u64; hdr_teachers * words],
            gbits: vec![0u64; hdr_groups * words],
        };
        for s in slots {
            let code = s.day as usize * PAIRS + s.pair as usize;
            idx.tbits[s.teacher as usize * words + code / 64] |= 1u64 << (code % 64);
            for &gid in s.groups.iter() {
                if gid != NONE {
                    idx.gbits[gid as usize * words + code / 64] |= 1u64 << (code % 64);
                }
            }
        }
        idx
    }
    #[inline]
    fn free(&self, entity: u32, code: usize, bits: &[u64]) -> bool {
        bits[entity as usize * self.words + code / 64] >> (code % 64) & 1 == 0
    }
    #[inline]
    fn answer(&self, q: &QueryRec, pairs: usize) -> u8 {
        let code = q.day as usize * pairs + q.pair as usize;
        match q.kind {
            0 => self.free(q.teacher, code, &self.tbits) as u8,
            1 => self.free(q.groups[0], code, &self.gbits) as u8,
            _ => {
                let t = self.free(q.teacher, code, &self.tbits);
                let g0 = self.free(q.groups[0], code, &self.gbits);
                let g1 = q.groups[1] == NONE || self.free(q.groups[1], code, &self.gbits);
                (t && g0 && g1) as u8
            }
        }
    }
}

struct NaiveIndex {
    t: HashMap<u32, HashSet<u16>>,
    g: HashMap<u32, HashSet<u16>>,
}

impl NaiveIndex {
    fn build(slots: &[SlotRec]) -> Self {
        let mut idx = NaiveIndex { t: HashMap::new(), g: HashMap::new() };
        for s in slots {
            let code = s.day * PAIRS as u16 + s.pair as u16;
            idx.t.entry(s.teacher).or_default().insert(code);
            for &gid in s.groups.iter() {
                if gid != NONE {
                    idx.g.entry(gid).or_default().insert(code);
                }
            }
        }
        idx
    }
    #[inline]
    fn answer(&self, q: &QueryRec, pairs: usize) -> u8 {
        let code = q.day * pairs as u16 + q.pair as u16;
        let tfree = q.kind == 1 || !self.t.get(&q.teacher).map_or(false, |s| s.contains(&code));
        let g0free = q.kind == 0 || !self.g.get(&q.groups[0]).map_or(false, |s| s.contains(&code));
        let g1free = q.kind != 2 || q.groups[1] == NONE
            || !self.g.get(&q.groups[1]).map_or(false, |s| s.contains(&code));
        (tfree && g0free && g1free) as u8
    }
}

// ---------- bench

fn median(v: &mut [f64]) -> f64 {
    v.sort_by(|a, b| a.partial_cmp(b).unwrap());
    v[v.len() / 2]
}

fn bench(paths: Vec<String>) {
    let genome = fs::read(&paths[0]).unwrap();
    let queries = fs::read(&paths[1]).unwrap();
    assert_eq!(get_u32(&genome, 0), MAGIC);
    assert_eq!(get_u32(&queries, 0), MAGIC);
    let slots_n = get_u32(&genome, 8) as usize;
    let days = get_u32(&genome, 12) as usize;
    let pairs = get_u32(&genome, 16) as usize;
    let teachers = get_u32(&genome, 20) as usize;
    let groups = get_u32(&genome, 24) as usize;
    let mut slots = Vec::with_capacity(slots_n);
    for i in 0..slots_n {
        let o = 28 + i * 20;
        slots.push(SlotRec {
            teacher: get_u32(&genome, o),
            groups: [get_u32(&genome, o + 8), get_u32(&genome, o + 12)],
            day: get_u16(&genome, o + 16),
            pair: genome[o + 18],
        });
    }
    let qn = get_u32(&queries, 8) as usize;
    let mut qs = Vec::with_capacity(qn);
    for i in 0..qn {
        let o = 16 + i * 20;
        qs.push(QueryRec {
            kind: queries[o],
            teacher: get_u32(&queries, o + 4),
            groups: [get_u32(&queries, o + 8), get_u32(&queries, o + 12)],
            day: get_u16(&queries, o + 16),
            pair: queries[o + 18],
        });
    }
    let codes_max = days * pairs;

    // flat
    let mut build_ms = Vec::with_capacity(REPEATS);
    let mut query_ns = Vec::with_capacity(REPEATS);
    let mut answers_flat = vec![0u8; qn];
    for rep in 0..REPEATS {
        let t = Instant::now();
        let idx = FlatIndex::build(teachers, groups, codes_max, &slots);
        if rep == 0 {
            build_ms.push(t.elapsed().as_secs_f64() * 1000.0);
        } else {
            build_ms.push(t.elapsed().as_secs_f64() * 1000.0);
        }
        let t = Instant::now();
        for (i, q) in qs.iter().enumerate() {
            answers_flat[i] = idx.answer(q, pairs);
        }
        query_ns.push(t.elapsed().as_secs_f64() * 1e9 / qn as f64);
    }
    let (fb, fq) = (median(&mut build_ms), median(&mut query_ns));

    // naive
    let mut nbuild_ms = Vec::with_capacity(REPEATS);
    let mut nquery_ns = Vec::with_capacity(REPEATS);
    let mut answers_naive = vec![0u8; qn];
    for _ in 0..REPEATS {
        let t = Instant::now();
        let idx = NaiveIndex::build(&slots);
        nbuild_ms.push(t.elapsed().as_secs_f64() * 1000.0);
        let t = Instant::now();
        for (i, q) in qs.iter().enumerate() {
            answers_naive[i] = idx.answer(q, pairs);
        }
        nquery_ns.push(t.elapsed().as_secs_f64() * 1e9 / qn as f64);
    }
    let (nb, nq) = (median(&mut nbuild_ms), median(&mut nquery_ns));

    if answers_flat != answers_naive {
        eprintln!("SELF-CHECK FAILED: flat != naive answers");
        std::process::exit(1);
    }
    fs::write(&paths[2], &answers_flat).unwrap();

    println!(
        "RUST variant=flat build_ms={:.2} ns_per_query={:.1} | naive build_ms={:.2} ns_per_query={:.1} | queries={} selfcheck=OK",
        fb, fq, nb, nq, qn
    );
}

// ---------- property tests

#[cfg(test)]
mod tests {
    use super::*;

    fn fill_from_slots(slots: &[SlotRec], t_occ: &mut HashSet<u32>, g_occ: &mut HashSet<u32>) {
        for s in slots {
            let code = s.day as u32 * PAIRS as u32 + s.pair as u32;
            t_occ.insert((s.teacher << 16) | code);
            for &gid in s.groups.iter() {
                if gid != NONE {
                    g_occ.insert((gid << 16) | code);
                }
            }
        }
    }

    fn sample_slots() -> Vec<SlotRec> {
        vec![
            SlotRec { teacher: 1, groups: [10, NONE], day: 0, pair: 0 },
            SlotRec { teacher: 2, groups: [10, 11], day: 0, pair: 1 },
            SlotRec { teacher: 1, groups: [12, NONE], day: 3, pair: 6 },
        ]
    }

    #[test]
    fn flat_bits_match_brute_force() {
        let slots = sample_slots();
        let mut t_occ = HashSet::new();
        let mut g_occ = HashSet::new();
        fill_from_slots(&slots, &mut t_occ, &mut g_occ);
        let idx = FlatIndex::build(TEACHERS, GROUPS, DAYS * PAIRS, &slots);
        let naive = NaiveIndex::build(&slots);
        let mut rng = Xorshift::new(42);
        for _ in 0..10_000 {
            let q = QueryRec {
                kind: rng.below(3) as u8,
                teacher: rng.below(4) as u32,
                groups: [rng.below(14) as u32, if rng.below(2) == 0 { NONE } else { rng.below(14) as u32 }],
                day: rng.below(DAYS as u64) as u16,
                pair: rng.below(PAIRS as u64) as u8,
            };
            let code = q.day as u32 * PAIRS as u32 + q.pair as u32;
            // brute force
            let tbusy = q.kind != 1 && t_occ.contains(&(((q.teacher as u32) << 16) | code));
            let g0busy = q.kind != 0 && g_occ.contains(&(((q.groups[0] as u32) << 16) | code));
            let g1busy = q.kind == 2 && q.groups[1] != NONE
                && g_occ.contains(&(((q.groups[1] as u32) << 16) | code));
            let expect = (!(tbusy || g0busy || g1busy)) as u8;
            assert_eq!(idx.answer(&q, PAIRS), expect, "flat {:?}", q);
            assert_eq!(naive.answer(&q, PAIRS), expect, "naive {:?}", q);
        }
    }

    #[test]
    fn absent_codes_are_free() {
        let slots = sample_slots();
        let idx = FlatIndex::build(TEACHERS, GROUPS, DAYS * PAIRS, &slots);
        let q = QueryRec { kind: 0, teacher: 199, groups: [0, NONE], day: 59, pair: 6 };
        assert_eq!(idx.answer(&q, PAIRS), 1);
    }

    #[test]
    fn occupied_codes_are_busy() {
        let slots = sample_slots();
        let idx = FlatIndex::build(TEACHERS, GROUPS, DAYS * PAIRS, &slots);
        let q = QueryRec { kind: 0, teacher: 1, groups: [10, NONE], day: 0, pair: 0 };
        assert_eq!(idx.answer(&q, PAIRS), 0);
        let q = QueryRec { kind: 2, teacher: 2, groups: [10, 11], day: 0, pair: 1 };
        assert_eq!(idx.answer(&q, PAIRS), 0);
    }
}

fn main() {
    let args: Vec<String> = env::args().collect();
    match args.get(1).map(|s| s.as_str()) {
        Some("gen") => gen(&args[2], &args[3]),
        Some("bench") => bench(args[2..].to_vec()),
        _ => {
            eprintln!("usage: flat-index-rig gen <genome> <queries> | bench <genome> <queries> <answers-out>");
            std::process::exit(2);
        }
    }
}
