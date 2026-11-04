import json,sys,itertools,random
sys.path.insert(0,'tools'); import roomsearch as RS, localsearch as LS
meta=json.load(open('out/lums-fal17/meta.json')); run=json.load(open('out/lums-fal17/test/run-feedback-120b.json')); sol=json.load(open('out/lums-fal17/test/sol-feedback-120b-300.json'))
classes,chosen=RS.pin_candidates(meta,run); s=RS.RoomSolver(meta,classes,chosen,seed=1); pb=LS.Problem(meta)
for x in sol['classes']:
 if x['classId'] in s.idx: s.place(s.idx[x['classId']],x['room'])
for cid,(k,t) in chosen.items(): pb.set_candidate(pb.idx[cid],k)
def ms(t): return [(wi,di,t['start'],t['length']) for wi,ch in enumerate(t['weeks']) if ch=='1' for di,chd in enumerate(t['days']) if chd=='1']
def allowed(c,t):
 out=[]
 for r in c['rooms']:
  rid=r['id']; rt=meta['rooms'].get(str(rid)) or meta['rooms'].get(rid)
  if not any(RS.room_blocked(rt['unavailable'],w,d,st,l) for (w,d,st,l) in ms(t)): out.append((rid,r.get('penalty',0)))
 return out
def set_time(cid,k):
 i=s.idx[cid]; t=classes[cid]['times'][k]; s.unplace(i); s.meetings[i]=ms(t); s.allowed[i]=allowed(classes[cid],t); pb.set_candidate(pb.idx[cid],k); chosen[cid]=(k,t)
def place_zero(cid,kn=None):
 i=s.idx[cid]; c=classes[cid]; ks=[kn] if kn is not None else range(len(c['times']))
 for k in ks:
  if k is None: continue
  if pb.violated_partners(pb.idx[cid],k): continue
  t=c['times'][k]; m=ms(t); ok=allowed(c,t); oldms=s.meetings[i]; olda=s.allowed[i]; oldroom=s.room[i]
  s.unplace(i); s.meetings[i]=m; s.allowed[i]=ok
  for rid,pen in ok:
   if s.conflicts(i,rid)==0:
    s.place(i,rid); pb.set_candidate(pb.idx[cid],k); chosen[cid]=(k,t); return k,rid
  s.unplace(i); s.meetings[i]=oldms; s.allowed[i]=olda
  if oldroom>=0: s.place(i,oldroom)
 return None
# unassign group 413,167,67; preserve rooms for rollback
ids=[413,167,67]; old={cid:(chosen[cid][0],s.room[s.idx[cid]],s.meetings[s.idx[cid]],s.allowed[s.idx[cid]]) for cid in ids}
for cid in ids: s.unplace(s.idx[cid])
# set 413 target cand30 and room83
set_time(413,30); r=s.allowed[s.idx[413]]; print('413 room allowed',r)
ok413=None
for rid,pen in r:
 s.place(s.idx[413],rid)
 if s.total_conflicts()==0: ok413=rid; break
 s.unplace(s.idx[413])
print('413 placed',ok413)
if ok413:
 # place other two greedily, with randomized restarts
 import random
 rng=random.Random(1)
 for t in range(200):
  # rollback 167/67
  for cid in [167,67]:
   s.unplace(s.idx[cid])
  if t%2: order=[167,67]
  else: order=[67,167]
  good=True
  for cid in order:
   r2=place_zero(cid)
   if r2 is None: good=False; break
  if good and s.total_conflicts()==0 and not pb.all_violating_pairs(): break
  # rollback
  for cid in [167,67]:
   i=s.idx[cid]; s.unplace(i)
   # restore old room/time
   k,room,m,a=old[cid]; pb.set_candidate(pb.idx[cid],k); s.meetings[i]=m; s.allowed[i]=a; chosen[cid]=(k,classes[cid]['times'][k])
   if room>=0: s.place(i,room)
 else:
  print('no good')
print('conf',s.total_conflicts(),'hard',len(pb.all_violating_pairs()))
for cid in ids: print(cid,'chosen',chosen[cid][0],'room',s.room[s.idx[cid]])
if s.total_conflicts()==0 and not pb.all_violating_pairs():
 out={'classes':[]}
 for cid,(k,t) in chosen.items():
  rid=s.room[s.idx[cid]] if cid in s.idx else None
  if rid is not None and rid<0: rid=None
  out['classes'].append(dict(classId=cid,candidate=k,days=t['days'],start=t['start'],length=t['length'],weeks=t['weeks'],room=rid))
 json.dump(out,open('/tmp/lums-joint3-sol.json','w')); print('wrote')
