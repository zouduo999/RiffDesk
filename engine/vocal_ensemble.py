"""Match anonymous vocal phrases across lead changes and changing duets."""
import itertools
import numpy as np
from scipy.ndimage import uniform_filter1d
from scipy.signal import resample_poly
from singer_identity import _unit, _embed, _phrases


def _regions(x):
    """Prefer boundaries at shared rests over fixed-length analysis chunks."""
    size=x.shape[1]//320
    mix=x[:,:size*320].sum(axis=0).reshape(size,320)
    rms=np.sqrt(np.mean(mix*mix,axis=1))
    quiet=rms<max(.00002,np.percentile(rms,95)*.018)
    runs=np.flatnonzero(np.diff(np.r_[0,quiet,0])).reshape(-1,2)
    # Resolve nearby candidate rests by depth first. Do not join the end
    # of one singer's phrase to the beginning of a different singer's line.
    cuts=[0]
    candidates=[]
    for a,b in runs:
        if b-a<6:
            continue
        point=(a+b)//2
        if point>=85 and size-point>=85:
            depth=float(np.mean(rms[a:b]))/min(b-a,20)
            candidates.append((depth,point))
    for depth,point in sorted(candidates):
        if not any(abs(c-point)<85 for c in cuts):
            cuts.append(point)
    cuts.sort()
    cuts.append(size)
    for first,last in zip(cuts,cuts[1:]):
        if last-first<=410:
            yield first,last
            continue
        # No rest: split on stable changes of source activity, then pool
        # evidence over several seconds rather than assigning each note.
        regions=list(_phrases(x[:,first*320:last*320]))
        if not regions:
            continue
        start=first
        for i,(_,b,_) in enumerate(regions):
            end=last if i+1==len(regions) else first+(b+regions[i+1][0])//2
            yield start,end
            start=end


def _overlap(x):
    size=x.shape[1]//320
    frames=x[:,:size*320].reshape(2,size,320)
    energy=np.mean(frames*frames,axis=2)
    high=energy.max(axis=0)
    corr=np.abs((frames[0]*frames[1]).mean(axis=1))/np.sqrt(energy.prod(axis=0)+1e-18)
    strong=high>max(1e-9,high.max()*.0004)
    both=(energy.min(axis=0)>.018*high)&(corr<.6)&strong
    power=energy.mean(axis=1)
    return bool(power.min()>.023*power.max() and both.sum()>max(15,strong.sum()*.23))


def _inventory(pair):
    x=resample_poly(pair,160,441,axis=1)
    threshold=max(.00008,np.sqrt(np.mean(x[:,::12]**2))*.07)
    groups=[]
    vec=[]
    weight=[]
    ranges=[]
    # Merge a short breath-split fragment with a nearby solo on the same
    # model output. An isolated vowel is a weak basis for changing singers.
    for a,b in _regions(x):
        clip=x[:,a*320:b*320]
        lane=-1 if _overlap(clip) else int(np.argmax(np.linalg.norm(clip,axis=1)))
        if ranges and lane>=0 and ranges[-1][2]==lane:
            start,end,_=ranges[-1]
            if b-start<=345 and min(end-start,b-a)<135:
                ranges[-1]=(start,b,lane)
                continue
        ranges.append((a,b,lane))
    for a,b,_ in ranges:
        clip=x[:,a*320:b*320]
        if b-a<30 or np.std(clip)<threshold:
            continue
        tracks=[clip.sum(axis=0)]
        if _overlap(clip):
            both=[_embed(ch) for ch in clip]
            if both[0]@both[1]<.82:
                tracks=list(clip)
        group=[]
        for lane,signal in enumerate(tracks):
            group.append(len(vec))
            vec.append(both[lane] if len(tracks)==2 else _embed(signal))
            weight.append(min(5,(b-a)/50.)*(1 if len(tracks)==1 else .85))
        groups.append((a,b,group))
    return groups,np.array(vec),np.array(weight)


def _solve(vectors,weights,groups,k):
    # Cosine clustering with a cannot-link constraint for simultaneous singers.
    pair=np.asarray([g for a,b,g in groups if len(g)==2],int)
    perms=np.array(list(itertools.permutations(range(k),2)))
    n=len(vectors)
    if n<k:
        return None
    best=None
    candidates=np.argsort(-weights,kind="stable")[:18]
    # Outlier phrases can attract all farthest-point initializations. Also
    # try combinations of solo exemplars, prioritizing sustained passages.
    seeds_list=[]
    for seed in candidates:
        seeds=[seed]
        while len(seeds)<k:
            d=1-(vectors@vectors[seeds].T).max(axis=1)
            d[seeds]=-1
            seeds.append(int(np.argmax(d*np.sqrt(weights))))
        seeds_list.append(seeds)
    solo=sorted((g[0] for a,b,g in groups if len(g)==1),key=lambda i:-weights[i])[:8]
    seeds_list.extend(itertools.combinations(solo,k))
    best_rank=-np.inf
    for seeds in seeds_list:
        centers=vectors[list(seeds)]
        old=None
        for _ in range(12):
            score=vectors@centers.T
            labels=score.argmax(axis=1)
            if len(pair):
                quality=score[pair[:,0,None],perms[:,0]]+score[pair[:,1,None],perms[:,1]]
                labels[pair]=perms[quality.argmax(axis=1)]
            if np.array_equal(labels,old) or len(set(labels))<k:
                break
            old=labels
            centers=_unit(np.array([(weights*(labels==i))@vectors for i in range(k)]))
        if len(set(labels))<k:
            continue
        goodness=np.average(np.sum(vectors*centers[labels],axis=1),weights=weights)
        # A cluster containing only one observation has perfect in-sample
        # similarity but provides no evidence of a recurring singer.
        singletons=np.count_nonzero(np.bincount(labels)==1)
        rank=goodness-(.032*singletons if n>=2*k else 0)
        if rank>best_rank:
            best_rank=rank
            best=(goodness,labels,centers)
    return best


def _sufficient(v,w,groups,sol,base,explicit):
    if sol is None or base is None:
        return False
    quality,labels,centers=sol
    nearest=(centers@centers.T-np.eye(3)).max()
    solo=np.array([g[0] for a,b,g in groups if len(g)==1],int)
    # Two separately sung passages far apart in the recording are more
    # trustworthy than several cuts through one continuous upper-register note.
    solo_repeats=[]
    for k in range(3):
        passages=[(a,b) for a,b,g in groups if len(g)==1 and labels[g[0]]==k]
        solo_repeats.append(len(passages)>=2 and passages[-1][0]-passages[0][1]>=200)
    recurring=all(solo_repeats)
    if nearest>(.89 if explicit else (.84 if recurring else .78)):
        return False
    if quality-base[0]<(.018 if explicit or recurring else .026):
        return False
    if explicit and not any(len(group)==2 for _,_,group in groups) and len(v)>=6 and not recurring:
        return False
    required_margin=.06 if recurring else .09
    for k in range(3):
        idx=np.where(labels==k)[0]
        if w[idx].sum()<(1.4 if explicit else 4.2):
            return False
        if explicit and len(idx)>1 and not np.any(labels[solo]==k) and len(solo)>=3:
            # Do not split a familiar timbre solely because its overlapping
            # estimates sound different from its isolated phrases.
            if nearest>.75:
                return False
        if not explicit or (len(idx)>1 and len(v)>=6):
            if not explicit and (len(idx)<2 or not np.any(labels[solo]==k)):
                return False
            # Validate recurring identities on phrases not used to construct
            # their own centroid. This rejects many octave changes of one singer.
            other_centers=np.delete(centers,k,axis=0)
            own=v[idx]
            holdout=_unit((w[idx]@own)[None,:]-w[idx,None]*own)
            margin=(holdout*own).sum(axis=1)-(own@other_centers.T).max(axis=1)
            if np.average(margin,weights=w[idx])<(.01 if explicit else required_margin):
                return False
    return True


def match(pair,explicit=False):
    groups,v,w=_inventory(pair)
    if len(v)<3:
        return None
    sol=_solve(v,w,groups,3)
    if not _sufficient(v,w,groups,sol,_solve(v,w,groups,2),explicit):
        return None
    _,ids,centers=sol
    order=list(dict.fromkeys(ids))
    routing=np.zeros((3,2,pair.shape[1]//882+2),'f')
    start=0
    for i,(a,b,g) in enumerate(groups):
        end=routing.shape[2] if i+1==len(groups) else (b+groups[i+1][0])//2
        for lane in range(2):
            dest=order.index(ids[g[min(lane,len(g)-1)]])
            routing[dest,lane,start:end]=1
        start=end
    return groups,routing,centers[order]


def render(pair,routing):
    out=np.zeros((3,pair.shape[1]),'f')
    # Interpolate only the actual routing changes, leaving sustained notes intact.
    smoothed=uniform_filter1d(routing,3,axis=-1,mode="nearest")
    for a in range(0,pair.shape[1],44100*10):
        b=min(a+44100*10,pair.shape[1])
        t=np.arange(a,b)/882-.5
        for dest in range(3):
            for lane in range(2):
                scale=np.interp(t,np.arange(routing.shape[-1]),smoothed[dest,lane])
                out[dest,a:b]+=pair[lane,a:b]*scale
    return out


def _anchors(pair,groups,routing):
    """Use this song's own solo phrases as temporary local context."""
    result={}
    for a,b,g in groups:
        if len(g)!=1 or b-a<90:
            continue
        target=int(routing[:,0,(a+b)//2].argmax())
        clip=pair[:,a*882:b*882].sum(axis=0)
        if target not in result or len(clip)>len(result[target]):
            result[target]=clip
    return result


def _with_context(model,signal,refs,labels,centers,old_gap):
    """Try a second inference with a short reference duet after the mixture."""
    if old_gap>.2 or any(v not in refs for v in labels):
        return None
    a,b=labels
    count=min(len(refs[a]),len(refs[b]),44100*4)
    context=np.zeros(count,'f')
    for i in (a,b):
        sample=refs[i]
        start=(len(sample)-count)//2
        part=sample[start:start+count]
        context+=part*(np.std(signal)*.7/max(float(np.std(part)),1e-6))
    context[:441]*=np.linspace(0,1,441)
    context[-441:]*=np.linspace(1,0,441)
    candidate=model(np.concatenate([signal,np.zeros(2205,'f'),context]))[:,:len(signal)].copy()
    sub=resample_poly(candidate,160,441,axis=1)
    if not _overlap(sub):
        return None
    fit=np.stack([_embed(s) for s in sub])@centers[[a,b]].T
    gap=float(fit.trace()-fit[::-1].trace())
    if abs(gap)<old_gap+.025:
        return None
    if gap<0:
        candidate=candidate[::-1]
        fit=fit[::-1]
    if fit.diagonal().min()<.4:
        return None
    return candidate


def refine(pair,solution,model,report):
    """Look for an unresolved duet inside either estimated stem of each chorus."""
    groups,routing,centers=solution
    out=render(pair,routing)
    refs=_anchors(pair,groups,routing)
    simultaneous=[(a,b) for a,b,g in groups if len(g)==2]
    triples=0
    perms=np.array(list(itertools.permutations(range(3))))
    for step,(a,b) in enumerate(simultaneous):
        report("复核多人重叠片段  %d / %d"%(step+1,len(simultaneous)))
        start,end=a*882,min(b*882,pair.shape[1])
        section=pair[:,start:end]
        if section.shape[1]<44100:
            continue
        best=None
        for lane in [0,1]:
            trial=model(section[lane])
            sub=resample_poly(trial,160,441,axis=1)
            if not _overlap(sub):
                continue
            power=np.mean(sub*sub,axis=1)
            if power.min()<.065*power.max():
                continue
            embeddings=np.stack([_embed(sub[0]),_embed(sub[1]),
                                  _embed(resample_poly(section[1-lane],160,441))])
            if embeddings[0]@embeddings[1]>.79:
                continue
            similarity=embeddings@centers.T
            scores=similarity[np.arange(3),perms]
            index=int(scores.mean(axis=1).argmax())
            if scores[index].min()<.36 or scores[index].mean()<.52:
                continue
            quality=scores[index].mean()+.1*power.min()/power.max()
            if best is None or quality>best[0]:
                aligned=np.empty((3,end-start),'f')
                aligned[perms[index]]=np.stack((trial[0],trial[1],section[1-lane]))
                i,j=perms[index,:2]
                gap=similarity[0,i]+similarity[1,j]-similarity[0,j]-similarity[1,i]
                best=(quality,aligned,lane,(i,j),float(gap))
        if best is None:
            continue
        triples+=1
        # Each pair contains far less interference than the original trio.
        # Keep the pass only if both estimates retain continuity with their
        # assigned source. In particular, never swap lanes by energy alone.
        voices=best[1]
        corrected=_with_context(model,section[best[2]],refs,best[3],centers,best[4])
        if corrected is not None:
            voices[list(best[3])]=corrected
        for i,j in ((0,1),(1,2),(0,2)):
            duet=model(voices[i]+voices[j])
            if np.dot(duet[0]-duet[1],voices[i]-voices[j])<0:
                duet=duet[::-1]
            base=voices[[i,j]]
            magnitude=np.sqrt(np.sum(base*base,axis=1)*np.sum(duet*duet,axis=1))
            similarity=np.sum(base*duet,axis=1)/np.maximum(1e-10,magnitude)
            if similarity.min()>(.87 if corrected is not None else .7):
                voices[[i,j]]=duet
        # Crossfade back to the previous assignment at phrase edges.
        gain=np.ones(end-start,'f')
        fade=min(1323,len(gain)//4)
        if start:
            gain[:fade]=np.linspace(0,1,fade)
        if end<pair.shape[1]:
            gain[-fade:]=np.linspace(1,0,fade)
        out[:,start:end]+=(best[1]-out[:,start:end])*gain
    return out,triples
