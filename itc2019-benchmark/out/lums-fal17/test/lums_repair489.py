import json,sys,random,copy,itertools
sys.path.insert(0,'tools'); import roomsearch as RS, localsearch as LS
meta=json.load(open('out/lums-fal17/meta.json')); run=json.load(open('out/lums-fal17/seed/lns-300-fb.json')); sol=json.load(open('out/lums-fal17/seed/lns-300-fb.json.sol.json'))
classes,chosen0=RS.pin_candidates(meta,run); base_rooms={x['classId']:x['room'] for x in sol['classes']}
# base solver/pb
s0=RS.RoomSolver(meta,classes,chosen0,seed=1); p0=LS.Problem(meta)
for cid,(k,t) in chosen0.items(): p0.set_candidate(p0.idx[cid],k)
for cid,rid in base_rooms.items():
 if cid in s0.idx and rid is not None: s0.place(s0.idx[cid],rid)
def ms(t): return [(wi,di,t['start'],t['length']) for wi,ch in enumerate(t['weeks']) if ch=='1' for di,chd in enumerate(t['days']) if chd=='1']
def allowed(c,t):
 out=[]
 for r in c['rooms']:
  rid=r['id']; rt=meta['rooms'].get(str(rid)) or meta['rooms'].get(rid)
  if not any(RS.room_blocked(rt['unavailable'],w,d,st,l) for (w,d,st,l) in ms(t)): out.append((rid,r.get('penalty',0)))
 return out
def clone():
 s=RS.RoomSolver(meta,classes,chosen0,seed=1); p=LS.Problem(meta)
 for cid,(k,t) in chosen0.items(): p.set_candidate(p.idx[cid],k)
 for cid,rid in base_rooms.items():
  if cid in s.idx and rid is not None: s.place(s.idx[cid],rid)
 return s,p,{cid:chosen0[cid] for cid in chosen0}
def unassign(p,s,ch,cid):
 p.chosen[p.idx[cid]]=-1
 if cid in s.idx: s.unplace(s.idx[cid])
def setc(p,s,ch,cid,k):
 i=s.idx[cid]; c=classes[cid]; t=c['times'][k]; m=ms(t); a=allowed(c,t)
 p.set_candidate(p.idx[cid],k); ch[cid]=(k,t); s.meetings[i]=m; s.allowed[i]=a; return m,a
def try_attempt(target_k,target_rid,hood,seed):
 rng=random.Random(seed); s,p,ch=clone()
 for cid in hood: unassign(p,s,ch,cid)
 # target
 m,a=setc(p,s,ch,489,target_k)
 if target_rid not in [r for r,_ in a]: return None
 s.place(s.idx[489],target_rid)
 # try several orders of the remaining; greedy with random tie
 rest=[c for c in hood if c!=489]
 for attempt in range(100):
  # reset neighborhood (except target) to unassigned
  for cid in rest: unassign(p,s,ch,cid)
  order=list(rest); rng.shuffle(order)
  ok=True
  for cid in order:
   i=s.idx[cid]; c=classes[cid]; opts=[]
   for k,t in enumerate(c['times']):
    if p.violated_partners(p.idx[cid],k): continue
    # set temporarily to test room
    m=ms(t); a=allowed(c,t); oldm=s.meetings[i]; olda=s.allowed[i]; oldroom=s.room[i]
    s.unplace(i); s.meetings[i]=m; s.allowed[i]=a
    for rid,pen in a:
     if s.conflicts(i,rid)==0:
      opts.append((k,rid,t,m,a))
    s.unplace(i); s.meetings[i]=oldm; s.allowed[i]=olda
    if oldroom>=0: s.place(i,oldroom)
   if not opts: ok=False; break
   k,rid,t,m,a=rng.choice(opts)
   s.unplace(i); s.meetings[i]=m; s.allowed[i]=a; s.place(i,rid)
   p.set_candidate(p.idx[cid],k); ch[cid]=(k,t)
  if ok and s.total_conflicts()==0 and not p.all_violating_pairs():
   return s,p,ch
  # rollback all rest to unassigned
  for cid in rest: unassign(p,s,ch,cid)
  # target still placed; ensure
 return None
# candidate targets: all 489 candidates/rooms with few blockers
targets=[]
for k,t in enumerate(classes[489]['times']):
 vp=p0.violated_partners(p0.idx[489],k)
 # room blockers at base
 for rid,pen in allowed(classes[489],t):
  # count blockers at base occupancy
  b=set()
  for (w,d,st,l) in ms(t):
   for (j,s2,l2) in s0.occ[rid].get((w,d),[]):
    if RS.overlap(st,l,s2,l2): b.add(s0.ids[j])
  hood={489}|{p0.ids[j] for j in vp}|b
  targets.append((len(vp),len(b),k,rid,hood))
targets.sort(key=lambda x:(x[0],x[1]))
print('targets',len(targets),'top',[(x[0],x[1],x[2],x[3],sorted(x[4])) for x in targets[:10]])
for idx,(hv,bn,k,rid,hood) in enumerate(targets[:80]):
 res=try_attempt(k,rid,list(hood),1000+idx)
 if res:
  s,p,ch=res; print('SUCCESS target',k,rid,'hood',sorted(hood),'conf',s.total_conflicts(),'hard',len(p.all_violating_pairs()))
  out={'classes':[]}
  for cid,(kk,t) in ch.items():
   rr=s.room[s.idx[cid]] if cid in s.idx else None
   if rr is not None and rr<0: rr=None
   out['classes'].append(dict(classId=cid,candidate=kk,days=t['days'],start=t['start'],length=t['length'],weeks=t['weeks'],room=rr))
  json.dump(out,open('/tmp/lums-489-repaired-sol.json','w')); break
else:
 print('no success')
