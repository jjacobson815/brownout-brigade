"""Diagnostic only: use rendered screen, OCR and mouse; no simulation state."""
import csv, io, json, re, subprocess, sys, time
from pathlib import Path
from PIL import ImageGrab
exe, mission, label, folder = sys.argv[1:]
out=Path(folder).resolve(); out.mkdir(parents=True,exist_ok=True)
origin=time.monotonic(); game=open(out/"game.log","wb"); events=open(out/"events.jsonl","w",buffering=1); proc=None
def log(event,**fields):
    row=dict(event=event,elapsed=round(time.monotonic()-origin,2),**fields)
    print(json.dumps(row),flush=True);events.write(json.dumps(row)+"\n")
def norm(s):return " ".join(re.findall(r"[a-z0-9]+",s.lower()))
def ocr(image,bounds=None):
    x0,y0,x1,y1=bounds or (0,0,*image.size)
    scale=2 if bounds else 1
    crop=image.crop((x0,y0,x1,y1));crop=crop.resize((crop.width*scale,crop.height*scale))
    buf=io.BytesIO();crop.save(buf,format="PNG")
    try:
        r=subprocess.run(["tesseract","stdin","stdout","--psm","11","tsv"],input=buf.getvalue(),capture_output=True,timeout=4,check=True)
    except (subprocess.TimeoutExpired,subprocess.CalledProcessError) as exc:
        log("OCR_UNAVAILABLE",bounds=bounds,reason=type(exc).__name__);return []
    groups={}
    for row in csv.DictReader(io.StringIO(r.stdout.decode(errors="replace")),delimiter="\t"):
        s=(row.get("text") or "").strip()
        if not s:continue
        key=tuple(row[k] for k in ("block_num","par_num","line_num"))
        x,y,w,h=(int(row[k]) for k in ("left","top","width","height"))
        groups.setdefault(key,[]).append((s,x0+x/scale,y0+y/scale,w/scale,h/scale))
    lines=[]
    for words in groups.values():
        x=min(w[1] for w in words);y=min(w[2] for w in words)
        right=max(w[1]+w[3] for w in words);bottom=max(w[2]+w[4] for w in words)
        lines.append(dict(text=" ".join(w[0] for w in words),x=round((x+right)/2),y=round((y+bottom)/2)))
    return lines
def snap(name):
    im=ImageGrab.grab();im.save(out/(name+".png"));lines=ocr(im)
    (out/(name+".txt")).write_text("\n".join(f"{r['x']},{r['y']} {r['text']}" for r in lines))
    return im,lines
def find(lines,phrase,exact=False):
    t=norm(phrase)
    return next((r for r in lines if (norm(r["text"])==t if exact else t in norm(r["text"]))),None)
def click(x,y,why,source):
    subprocess.run(["xdotool","mousemove",str(x),str(y),"click","1"],check=True,timeout=5)
    log("CLICK",x=x,y=y,why=why,source=source)
def click_line(r,why):
    if not r:return False
    click(r["x"],r["y"],why,r["text"]);return True
def launch(direct=False):
    global proc
    args=[str(Path(exe).resolve()),"--rendering-method","gl_compatibility","--audio-driver","Dummy","--resolution","1280x720","--position","0,0","--max-fps","30"]
    if direct:args+=["--","--mission",mission,"--seed","10205"]
    proc=subprocess.Popen(args,cwd=str(Path(exe).resolve().parent),stdout=game,stderr=subprocess.STDOUT)
    time.sleep(2)
    if proc.poll() is not None:raise RuntimeError("Packaged game exited on launch")
    log("LAUNCH",mode="direct test entry" if direct else "normal menu",mission=mission)
def stop():
    if proc is not None and proc.poll() is None:
        proc.terminate()
        try:proc.wait(timeout=5)
        except subprocess.TimeoutExpired:proc.kill();proc.wait(timeout=5)
def match_visible(lines):
    words=norm(" ".join(r["text"] for r in lines))
    return "minimap" in words and ("buildings" in words or "pwr" in words)
def start_control(lines):
    return next((r for phrase in ["START MISSION","BEGIN MISSION","PLAY MISSION","START","BEGIN","DEPLOY"] if (r:=find(lines,phrase,True))),None)
def ground(image):
    # Pixel evidence only: clear-looking visible green/brown terrain, not fog,
    # bright ore, or the central start structure. This is a novice guess.
    w,h=image.size; choices=[]
    for y in range(int(h*.36),int(h*.78),30):
        for x in range(int(w*.25),int(w*.73),30):
            if abs(x-w*.5)<80 and abs(y-h*.5)<80:continue
            pixels=list(image.crop((x-10,y-10,x+11,y+11)).convert("RGB").getdata())
            score=sum(1 for r,g,b in pixels if 35<r<160 and 42<g<170 and 30<b<140 and abs(r-g)<50 and abs(g-b)<65)/len(pixels)
            if score>.94:choices.append((abs(x-w*.56)+abs(y-h*.60),x,y))
    return min(choices)[1:] if choices else None
def menu_visible(lines):
    return bool(find(lines,"BROWNOUT BRIGADE") and (find(lines,"MISSION BRIEFING") or find(lines,"START MATCH")))
def wait_screen(prefix, predicate, seconds=90, hud=False):
    until=time.monotonic()+seconds; n=0; im=None; lines=[]
    while time.monotonic()<until and proc.poll() is None:
        im,lines=snap(f"{prefix}-{n:02d}")
        if hud:
            w,h=im.size
            side=ocr(im,(int(w*.81),0,w,h))
            lines=lines+side
        if predicate(lines):return im,lines,True
        n+=1;time.sleep(2)
    log("SCREEN_WAIT_EXPIRED",prefix=prefix,attempts=n,seconds=seconds)
    return im,lines,False
try:
    launch();im,lines,menu=wait_screen("menu",menu_visible)
    log("MENU",verified=menu,ocr=" ".join(r["text"] for r in lines))
    started=False
    if menu and click_line(find(lines,label) or find(lines,label.split(": ",1)[-1]),"select requested visible mission"):
        time.sleep(2);im,lines=snap("menu-selected")
        if click_line(find(lines,"MISSION BRIEFING"),"open visible briefing"):
            im,lines,brief=wait_screen("briefing",lambda r:bool(start_control(r)),30)
            log("BRIEFING",start_visible=brief,ocr=" ".join(r["text"] for r in lines))
            # If briefing start is OCR-verifiable, use the visible button.
            if brief and click_line(start_control(lines),"begin as labeled"):
                im,lines,started=wait_screen("menu-started",match_visible,90,True)
    if not started:
        log("ENTRY_NOT_VERIFIED",reason="menu or briefing start not OCR-verifiable; use documented command line solely to enter requested mission")
        stop();launch(True)
        im,lines,visible=wait_screen("direct-entry",lambda r:match_visible(r) or bool(start_control(r)),90,True)
        if visible and not match_visible(lines) and click_line(start_control(lines),"begin visible direct-entry briefing"):
            im,lines,visible=wait_screen("direct-started",match_visible,90,True)
        started=visible and match_visible(lines)
    if not started:
        log("MISSION_UNVERIFIED",ocr=" ".join(r["text"] for r in lines));sys.exit(2)
    log("MISSION_VISIBLE",mission=mission,ocr=" ".join(r["text"] for r in lines))
    start=time.monotonic();last_action=0;last_idle=-20;queued=set();placed=set();terminal=False
    for i in range(61):
        deadline=start+i*10
        if deadline>time.monotonic():time.sleep(deadline-time.monotonic())
        if proc.poll() is not None:
            log("GAME_EXIT",code=proc.returncode,mission_seconds=round(time.monotonic()-start,2));break
        elapsed=round(time.monotonic()-start,2)
        name=f"mission-{i*10:03d}";im,lines=snap(name);w,h=im.size
        sidebar=ocr(im,(int(w*.81),0,w,h))
        (out/(name+"-sidebar.txt")).write_text("\n".join(f"{r['x']},{r['y']} {r['text']}" for r in sidebar))
        all_text=" ".join(r["text"] for r in lines)
        hint=" ".join(r["text"] for r in sidebar if r["y"]>=h*.83)
        cards=[r for r in sidebar if h*.34<=r["y"]<=h*.78]
        card_text=" ".join(r["text"] for r in cards)
        log("SCREEN",mission_seconds=elapsed,screenshot=name+".png",hint=hint,cards=card_text,ocr=all_text)
        if any(find(lines,t,True) for t in ("MISSION COMPLETE","MISSION FAILED","VICTORY","DEFEAT")):
            log("TERMINAL_VISIBLE",mission_seconds=elapsed,ocr=all_text);terminal=True;break
        htext=norm(hint);ctext=norm(card_text);action=False
        m=re.search(r"\b(?:build|train|queue)\s+(?:a|an|the)?\s*([a-z0-9 ]{2,55})",htext)
        if m:
            phrase=m.group(1).strip()
            def card_label(row):
                return re.sub(r"\s+(?:ready|\d+)(?:\s+\d+)?$", "", norm(row["text"])).strip()
            matches=[r for r in cards if (s:=card_label(r)) and len(s)>2 and not s.isdigit() and s in phrase and not re.search(r"\b(?:ready|buildings|defenses|infantry|vehicles|aircraft|repair|sell|primary)\b",s)]
            matches.sort(key=lambda r:len(card_label(r)),reverse=True)
            card=matches[0] if matches else None;key=card_label(card) if card else None
            if key and key not in queued:
                click_line(card,"visible build/train/queue cue: "+hint);queued.add(key);action=True
            elif key and key in queued and key not in placed and "place" in htext and re.search(r"\bready\b",ctext):
                spot=ground(im)
                if spot:
                    click(*spot,"visible READY and place instruction; clear-looking terrain only",hint+" / "+card_text);placed.add(key);action=True
        if action:
            last_action=elapsed;time.sleep(1);snap(f"click-{i*10:03d}-after")
        elif elapsed-last_action>=20 and elapsed-last_idle>=20 and sidebar:
            last_idle=elapsed;log("NO_CONFIDENT_NEXT_STEP_20S",mission_seconds=elapsed,hint=hint,cards=card_text,screen=name+".png",note="No action found in visible OCR; not proof simulation was idle.")
    log("END",mission=mission,terminal_visible=terminal,mission_seconds=round(time.monotonic()-start,2))
finally:
    stop();events.close();game.close()
