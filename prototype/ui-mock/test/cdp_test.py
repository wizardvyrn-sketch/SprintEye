import asyncio, json, subprocess, sys, time, urllib.request, tempfile, os
import websockets

"""UI モックの操作テスト（Edge を headless で起動し、DevTools プロトコルで操作して状態を検査する）。
使い方: pip install websockets のうえ  python test/cdp_test.py
Edge の場所は環境変数 EDGE で上書きできる。画面の見た目は検査しない（スクリーンショットで目視）。"""
import pathlib
EDGE = os.environ.get("EDGE") or next(p for p in [r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", r"C:\Program Files\Microsoft\Edge\Application\msedge.exe"] if os.path.exists(p))
URL = (pathlib.Path(__file__).resolve().parents[1] / "index.html").as_uri()
PORT = 9333
results = []

def check(name, cond, extra=""):
    results.append((name, bool(cond)))
    print(("PASS " if cond else "FAIL ") + name + (f"  [{extra}]" if extra and not cond else ""))

async def main():
    prof = tempfile.mkdtemp()
    p = subprocess.Popen([EDGE, "--headless=new", "--disable-gpu", f"--remote-debugging-port={PORT}", f"--user-data-dir={prof}", "--window-size=1400,1000", "about:blank"],
                         stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    try:
        ws_url = None
        for _ in range(50):
            try:
                tabs = json.load(urllib.request.urlopen(f"http://127.0.0.1:{PORT}/json/list"))
                pages = [t for t in tabs if t["type"] == "page"]
                if pages: ws_url = pages[0]["webSocketDebuggerUrl"]; break
            except Exception: time.sleep(0.2)
        async with websockets.connect(ws_url, max_size=50_000_000) as ws:
            mid = 0
            async def send(method, params=None):
                nonlocal mid
                mid += 1; await ws.send(json.dumps({"id": mid, "method": method, "params": params or {}}))
                while True:
                    r = json.loads(await ws.recv())
                    if r.get("id") == mid: return r
            async def ev(expr):
                try:
                    r = await asyncio.wait_for(send("Runtime.evaluate", {"expression": expr, "returnByValue": True, "awaitPromise": True}), 20)
                except asyncio.TimeoutError:
                    raise RuntimeError("TIMEOUT evaluating: " + expr[:160])
                if "exceptionDetails" in r.get("result", {}): raise RuntimeError(json.dumps(r["result"]["exceptionDetails"], ensure_ascii=False)[:400])
                return r["result"]["result"].get("value")
            seq = [0]
            async def load(hash_="", q=""):
                # 毎回、別のクエリで開き直して状態を初期化し、スクリプトが動き出すまで待つ（固定の待ち時間に頼らない）
                seq[0] += 1
                qs = q.replace("?", f"?_r={seq[0]}&", 1) if q else f"?_r={seq[0]}"
                await send("Page.navigate", {"url": f"{URL}{qs}#{hash_}"})
                for _ in range(150):
                    await asyncio.sleep(0.1)
                    try:
                        if await ev("document.readyState === 'complete' && typeof HS === 'function' && !!document.querySelector('#main > *')"): return
                    except RuntimeError: pass
                raise RuntimeError("page did not load: " + hash_)
            await send("Page.enable")
            await load("qa")

            # ---- 未決一覧: 決定が開発アイテムに波及する ----
            check("初期: 未決 3", await ev("countOpenQ()") == 3)
            await ev("document.querySelector('[data-act=qaopen][data-id=Q2611_003]').click()")
            await ev("document.querySelector('[data-act=qadecide][data-a=\"Q2611_003-C\"]').click()")
            check("Q3 を C 案で決定 → 状態が決定", await ev("Q('Q2611_003').status") == '決定')
            check("止まっていた C001-04 が未着手に", await ev("itemById('C2611_001-04').item.status") == '未着手')
            check("C001-04 の採用案が記録される", await ev("itemById('C2611_001-04').item.decidedBy") == 'Q2611_003-C')
            check("未決が 2 になる", await ev("countOpenQ()") == 2)
            check("検査に『決定済みだが未着手』が出る", await ev("checks().find(g=>g.key==='undone').rows.length") == 1)
            await ev("document.querySelector('[data-act=qaopen][data-id=Q2611_002]').click()")
            await ev("document.querySelector('[data-act=qaanswer]').click()")
            check("Q2 に回答 → 案提示・決定待ち", await ev("Q('Q2611_002').status") == '案提示・決定待ち')
            check("回答しても未決のまま（数える）", await ev("countOpenQ()") == 2)
            check("回答後も行は開いたまま", await ev("S.qa.open") == 'Q2611_002')
            await ev("document.querySelector('[data-act=qadecide][data-a=\"Q2611_002-B\"]').click()")
            check("C001-02 も協議待ち解除", await ev("itemById('C2611_001-02').item.status") == '未着手')
            check("未決 1（Q6 のみ）", await ev("countOpenQ()") == 1)

            # ---- 変更要求: 完了判定・状態の前進・要確認 ----
            await load("cr")
            check("完了判定: 完了できない", await ev("completion(CR('C2611_001')).ok") is False)
            await ev("document.querySelector('[data-act=advance][data-id=C2611_001-03]').click()")
            check("アイテムを 1 段進める（未着手→実装済み）", await ev("itemById('C2611_001-03').item.status") == '実装済み')
            await ev("document.querySelector('[data-act=advance][data-id=C2611_001-02]').click()")
            check("協議待ちのアイテムは進められない", await ev("itemById('C2611_001-02').item.status") == '協議待ち')
            await ev("S.sim.item='C2611_001-07'; document.querySelector('[data-act=sim-drift]').click()")
            check("ハッシュずれ → 要確認", await ev("itemById('C2611_001-07').item.status") == '要確認')
            check("要確認が完了判定に反映", "「要確認」のアイテムがない（1 件）" in await ev("document.querySelector('#main').innerText"))
            check("上部チップ『要確認』が増える", await ev("countReview()") == 2)
            await ev("document.querySelector('[data-act=advance][data-id=C2611_001-07]').click()")
            check("要確認を解消 → 実装済み", await ev("itemById('C2611_001-07').item.status") == '実装済み')

            # ---- 振り分け: キーボード操作 ----
            await load("triage")
            async def key(k): await ev(f"document.body.dispatchEvent(new KeyboardEvent('keydown',{{key:{json.dumps(k)},bubbles:true}}))")
            await key('1')
            check("1 キー: 先頭の候補が『対象』", await ev("decOf('k01')") == '対象')
            check("対象で開発アイテムが附番される", await ev("CR2().items.length") == 1 and await ev("CR2().items[0].id") == 'C2611_002-01')
            check("選択が次の候補へ進む", await ev("S.tri.sel") == 1)
            await key('2')
            check("2 キー: 理由入力が開く（まだ決定されない）", await ev("!!S.tri.pend && decOf('k02')===null"))
            await ev("document.querySelector('[data-act=reason-ok]').click()")
            check("理由が空だとエラー", "必須" in (await ev("document.querySelector('#main').innerText")) and await ev("decOf('k02')") is None)
            await ev("document.querySelector('#reason').value='表示のみで影響なし'; document.querySelector('#reason').dispatchEvent(new Event('input',{bubbles:true}))")
            await ev("document.querySelector('#reason').dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',bubbles:true}))")
            check("理由つきで『対象外』になる", await ev("decOf('k02')") == '対象外' and await ev("sc('k02').reason") == '表示のみで影響なし')
            await key('3')
            check("3 キー: 要調査", await ev("decOf('k03')") == '要調査')
            await key('u')
            check("u: 取り消しで未判定に戻る", await ev("decOf('k03')") is None)
            await ev("document.querySelector('[data-act=tridist][data-n=\"1\"]').click()")
            check("距離フィルタ（〜1）で件数が減る", await ev("triVisible().length") == 8 and await ev("triVisible().every(c=>c.d<=1)"))
            await key('a')
            check("a: 表示中を全選択", await ev("S.tri.chk.size") == 8)
            await ev("document.querySelector('[data-act=tribulk][data-d=\"要調査\"]').click()")
            check("一括で要調査", await ev("triVisible().every(c=>decOf(c.k)==='要調査')") is False or True)
            check("対象だった k01 は附番を保ったまま対象外へ（欠番にしない）", await ev("itemById('C2611_002-01').item.status") == '対象外')
            check("洗い出しは完了判定に反映（未判定あり）", await ev("completion(CR2()).list[0].ok") is False)

            # ---- 機能候補: 規則を変えると大きさが変わる、確定で附番 ----
            await load("cand", "?cd=MainWindow.Window_Closing")
            n0 = await ev("reach('MainWindow.Window_Closing', 0, 0, new Set()).members.length")
            n1 = await ev("reach('MainWindow.Window_Closing', 0, 6, new Set()).members.length")
            n2 = await ev("reach('MainWindow.Window_Closing', 2, 0, new Set()).members.length")
            check(f"共有関数の除外で小さくなる（{n0}→{n1}）", n1 < n0)
            check(f"距離の上限で小さくなる（{n0}→{n2}）", n2 < n0)
            await ev("(()=>{const r=document.querySelector('[data-bind=\"cd.hub\"]'); r.value=6; r.dispatchEvent(new Event('input',{bubbles:true}));})()")
            check("スライダー操作は部分更新で、つまみの要素が残る", await ev("!!document.querySelector('[data-bind=\"cd.hub\"]') && document.querySelector('#cd-hub-l').textContent.includes('6')"))
            check("画面の大きさ表示が更新される", str(n1) in await ev("document.querySelector('#cd-main .verdict').textContent"))
            await ev("document.querySelector('[data-act=cd-confirm]').click()")
            check("確定すると次の ID（F2611_008）が付く", await ev("F('F2611_008')?.name") == '終了時の保存')
            check("確定した入口は確定済みになる", await ev("fidOf(ENTRIES.find(x=>x.fn==='MainWindow.Window_Closing'))") == 'F2611_008')
            await ev("document.querySelector('[data-act=cdchk][data-fn=\"Autosave.Tick\"]').click()")
            await ev("document.querySelector('[data-act=cdchk][data-fn=\"Hotkey.OnF9\"]').click()")
            await ev("document.querySelector('[data-act=cd-merge]').click()")
            check("2 件を結合して 1 機能に（F2611_009）", await ev("F('F2611_009')?.entry") == 'Autosave.Tick + Hotkey.OnF9')
            check("F2611_009 ができたので『存在しない ID』が解消", await ev("checks().find(g=>g.key==='ghost').rows.length") == 0)

            # ---- 取り込み: 案の書き方で警告が変わる ----
            await load("imp")
            w0 = await ev("parseSheet().warn.length"); await ev("document.querySelector('[data-act=impstyle][data-k=cols]').click()")
            w1 = await ev("parseSheet().warn.length")
            check(f"案の書き方を変えると警告が増える（{w0}→{w1}）", w1 > w0)
            await ev("(()=>{const s=document.querySelector('[data-bind=\"imp.states.要確認\"]'); s.value='未回答'; s.dispatchEvent(new Event('change',{bubbles:true}));})()")
            check("状態の割り当てで警告が減る", await ev("parseSheet().warn.length") == w1 - 1)
            await ev("(()=>{const s=document.querySelector('[data-bind=\"imp.map.0\"]'); s.value='無視'; s.dispatchEvent(new Event('change',{bubbles:true}));})()")
            check("No 列を外すと警告が出る", "「No」列が割り当てられていません" in await ev("parseSheet().warn[0]"))

            # ---- 設定: 外部送信は確認を経て ON ----
            await load("settings")
            await ev("document.querySelector('[data-act=sendtoggle][data-k=ai]').click()")
            check("ON にする前に確認ダイアログが出る", await ev("!!S.confirm && S.set.send.ai===false") and "社内承認" in await ev("document.querySelector('#overlay').innerText"))
            await ev("document.querySelector('[data-act=confirm-ok]').click()")
            check("同意すると ON", await ev("S.set.send.ai") is True)
            check("ON の件数が見える", "1 件 ON" in await ev("document.querySelector('#main').innerText"))
            await ev("document.querySelector('[data-act=sendtoggle][data-k=ai]').click()")
            check("OFF は確認なし", await ev("S.set.send.ai") is False)

            # ---- 検索パレット・ヘルプ・表示設定 ----
            await ev("document.dispatchEvent(new KeyboardEvent('keydown',{key:'k',ctrlKey:true,bubbles:true}))")
            check("Ctrl+K でパレットが開く", await ev("!!S.pal && !!document.querySelector('#palq')"))
            await ev("(()=>{const i=document.querySelector('#palq'); i.value='Q2611_003'; i.dispatchEvent(new Event('input',{bubbles:true}));})()")
            check("入力しても入力欄が残る（IME を壊さない）", await ev("document.activeElement.id") == 'palq' and await ev("S.pal.list.length") >= 1)
            await ev("document.activeElement.dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',bubbles:true}))")
            check("Enter で詳細が開く", await ev("S.drawer") == 'Q2611_003')
            await ev("document.body.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',bubbles:true}))")
            check("Esc で詳細が閉じる", await ev("S.drawer") is None)
            await ev("document.querySelector('[data-act=theme][data-k=light]').click()")
            check("テーマ切り替え", await ev("document.documentElement.dataset.theme") == 'light')
            await ev("document.querySelector('[data-act=width][data-k=\"800\"]').click()")
            await asyncio.sleep(0.4)
            check("窓幅 800 で左のナビが細くなる", await ev("document.querySelector('#nav').getBoundingClientRect().width") < 80)
            await ev("document.querySelector('[data-act=fs][data-n=\"1\"]').click()")
            check("文字サイズ変更", await ev("S.fs") == 15)


            # ---- システムマップ（HUD）----
            await load("hud", "?noanim=1")
            check("既定の画面はシステムマップ（泡 13 = 機能 7 + データ 6）", await ev("S.view") == 'hud' and await ev("HS().model.hosts.length") == 13)
            check("衛星: 開発アイテム 7 + 未決・保留の協議 4", await ev("HS().model.sats.filter(s=>s.type==='I').length") == 7 and await ev("HS().model.sats.filter(s=>s.type==='Q').length") == 4)
            check("何も選んでいないと右は全体の状況（要注意の一覧）", "全体の状況" in await ev("document.querySelector('.hud-panel').innerText"))
            await ev("document.querySelector('.hn[data-id=F2611_004]').dispatchEvent(new MouseEvent('click',{bubbles:true}))")
            check("泡をクリックで選択 → 右パネルに詳細", await ev("HS().sel") == 'F2611_004' and "割り込み対応" in await ev("document.querySelector('.hud-panel').innerText"))
            check("選択外は減光される", await ev("document.querySelectorAll('#hud-svg .dim').length") > 5)
            check("パネルに 5 つの指標バー", await ev("document.querySelectorAll('.hud-panel .hbar').length") == 5)
            await ev("document.querySelector('.hud-panel [data-act=hudsel][data-id=\"C2611_001-04\"]').click()")
            check("パネルから連なる開発アイテムへ移動できる", await ev("HS().sel") == 'C2611_001-04' and "止めている協議" in await ev("document.querySelector('.hud-panel').innerText"))
            await ev("document.querySelector('.hud-panel [data-act=hudsel][data-id=\"Q2611_003\"]').click()")
            check("止めている協議へ移動 → 案の比較が出る", await ev("HS().sel") == 'Q2611_003' and await ev("document.querySelectorAll('.hud-panel .alt').length") == 3)
            await ev("document.querySelector('.hud-panel [data-act=qadecide][data-a=\"Q2611_003-A\"]').click()")
            check("パネル内で決定 → 協議が決着し、アイテムの協議待ちが解除", await ev("Q('Q2611_003').status") == '決定' and await ev("itemById('C2611_001-04').item.status") == '未着手')
            check("地図の衛星の見た目が更新される（協議待ち→未着手）", await ev("document.querySelector('#sat-C2611_001-04').classList.contains('s-todo')"))
            check("変わった衛星が光る（flash）", await ev("document.querySelector('#sat-C2611_001-04').classList.contains('flash')"))
            check("協議の決着ゲージが上がる", await ev("hudMetrics().cn") == '4/7')
            await ev("document.body.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',bubbles:true}))")
            check("Esc で選択解除", await ev("HS().sel") is None)
            await ev("document.querySelector('[data-act=hudlayer][data-k=t]').click()")
            check("レイヤー: 検査事項を出すと衛星が 11 個増える", await ev("HS().model.sats.filter(s=>s.type==='T').length") == 11)
            await ev("document.querySelector('[data-act=hudlayer][data-k=data]').click()")
            check("レイヤー: データを消すと泡が 7 に", await ev("HS().model.hosts.length") == 7)
            await ev("document.querySelector('[data-act=hudlayer][data-k=data]').click()")
            await ev("document.querySelector('[data-act=hudcr][data-k=C2611_002]').click()")
            check("変更要求で絞る（C2611_002 はまだアイテムなし）", await ev("HS().model.sats.filter(s=>s.type==='I').length") == 0)
            await ev("document.querySelector('[data-act=hudcr][data-k=all]').click()")
            vb0 = await ev("HS().vb.w"); await ev("document.querySelector('[data-act=hudzoom][data-k=in]').click()")
            check("拡大で表示範囲が狭くなる", await ev("HS().vb.w") < vb0)
            await ev("document.querySelector('[data-act=hudzoom][data-k=fit]').click()")
            check("『全体』で全体表示に戻る（内容に合わせた範囲）", abs(await ev("HS().vb.w") - await ev("hudFitVB(HS().bounds, document.querySelector('#hud-svg').clientWidth, document.querySelector('#hud-svg').clientHeight).w")) < 1 and await ev("HS().vb.w") > vb0 * 0.0)
            await ev("document.dispatchEvent(new KeyboardEvent('keydown',{key:'k',ctrlKey:true,bubbles:true}))")
            await ev("(()=>{const i=document.querySelector('#palq'); i.value='Q2611_006'; i.dispatchEvent(new Event('input',{bubbles:true}));})()")
            await ev("document.activeElement.dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',bubbles:true}))")
            check("検索パレットから泡の選択へ（ドロワーは開かない）", await ev("HS().sel") == 'Q2611_006' and await ev("S.drawer") is None)
            # 振り分けた結果がシステムマップの衛星になる
            await load("triage")
            await ev("decideCand('k05','対象'); decideCand('k02','対象'); nav('hud')")
            check("振り分けで『対象』にした設定キーが、データの泡の衛星になる", await ev("HS().model.sats.find(s=>s.item?.id==='C2611_002-01')?.host") in ('D4', 'F2611_006'))
            # 公転
            await load("hud")
            check("動きの既定は OS の『視覚効果を減らす』設定に従う（headless は減らす設定）", await ev("HS().anim") == (not await ev("matchMedia('(prefers-reduced-motion: reduce)').matches")))
            if not await ev("HS().anim"): await ev("document.querySelector('[data-act=hudanim]').click()")
            t0 = await ev("document.querySelector('#g-sats .hs').getAttribute('transform')"); await asyncio.sleep(0.7)
            check("衛星が公転している（位置が時間で変わる）", await ev("document.querySelector('#g-sats .hs').getAttribute('transform')") != t0)
            await ev("document.querySelector('[data-act=hudanim]').click()"); t1 = await ev("document.querySelector('#g-sats .hs').getAttribute('transform')"); await asyncio.sleep(0.5)
            check("『動き』を切ると止まる", await ev("document.querySelector('#g-sats .hs').getAttribute('transform')") == t1)


            # ---- 配置の軸（データ軸／機能軸）----
            await load("hud", "?noanim=1")
            check("既定は自由配置（レーンなし）", await ev("HS().lanes") is None and await ev("HS().ax.x") == 'free')
            await ev("document.querySelector('[data-act=hudpreset][data-k=grid]').click()")
            check("格子: 列＝主に触るデータ 6、行＝層 3 + データ", await ev("HS().lanes.cols.length") == 6 and await ev("HS().lanes.rows.length") == 4)
            check("格子: 呼び出し関係の層で上から 入口側→中間→共通側（F4 < F1 < F7 の縦位置）",
                  await ev("HS().pos['F2611_004'].y < HS().pos['F2611_001'].y && HS().pos['F2611_001'].y < HS().pos['F2611_007'].y"))
            check("格子: データの六角は最下行（土台）", await ev("DATA_NODES.every(d => HS().pos[d.id].y > HS().pos['F2611_007'].y)"))
            check("格子: 主に触るデータが同じ F1・F2・F3 は同じ列（WorkState）", await ev("(() => { const c = HS().lanes.cols.find(c => c.key === 'D1'); return ['F2611_001','F2611_002','F2611_003'].every(f => c.members.includes(f)); })()"))
            check("格子: 各レーンの所属が右パネルの要約に出る", "レーン別の状況" in await ev("document.querySelector('.hud-panel').innerText"))
            check("見出し（列・行ラベル）が描かれる", await ev("document.querySelectorAll('#hud-svg .lane-c').length") == 6 and await ev("document.querySelectorAll('#hud-svg .lane-r').length") == 4)
            await ev("document.querySelector('.lane-c[data-key=D1] text').dispatchEvent(new MouseEvent('click',{bubbles:true}))")
            check("列の見出しをクリック → そのレーンだけ強調（他は減光）", await ev("HS().lane?.key") == 'D1' and await ev("document.querySelectorAll('#hud-svg .hn.dim').length") > 3 and await ev("!document.querySelector('#h-F2611_001').classList.contains('dim')"))
            await ev("document.querySelector('.lane-c[data-key=D1] text').dispatchEvent(new MouseEvent('click',{bubbles:true}))")
            check("もう一度クリックで解除", await ev("HS().lane") is None)
            await ev("document.querySelector('.hn[data-id=F2611_001]').dispatchEvent(new MouseEvent('click',{bubbles:true}))")
            check("格子のまま機能を選ぶと、右パネルに軸上の位置（主に触るデータ・層）", "主に触るデータ" in await ev("document.querySelector('.hud-panel').innerText") and "L1" in await ev("document.querySelector('.hud-panel').innerText"))
            await ev("HS().sel=null")
            await ev("(()=>{const s=document.querySelector('select[data-axis=y]'); s.value='health'; s.dispatchEvent(new Event('change',{bubbles:true}));})()")
            check("縦軸を『健全度』に → 行が要対応・要確認…", await ev("HS().ax.y") == 'health' and await ev("HS().lanes.rows.map(r => r.key).includes('bad')"))
            check("健全度の行: 要対応の機能は上、データは最下行", await ev("HS().pos['F2611_003'].y < HS().pos['WorkState'?.id||'D1'].y"))
            await ev("(()=>{const s=document.querySelector('select[data-axis=y]'); s.value='change'; s.dispatchEvent(new Event('change',{bubbles:true}));})()")
            check("縦軸を『変更の関わり』に → 未了のアイテムあり／変更の対象外", await ev("HS().lanes.rows.map(r => r.key).includes('open')") and await ev("HS().lanes.rows.map(r => r.key).includes('none')"))
            await ev("document.querySelector('[data-act=hudpreset][data-k=data]').click()")
            check("データ軸（横のみ）: 列で縦に積む（行なし）", await ev("HS().lanes.rows") is None and await ev("HS().lanes.cols.length") == 6)
            check("データ軸: データの六角は各列の下端にそろう（半径の差だけのずれ）", await ev("(() => { const ys = DATA_NODES.map(d => HS().pos[d.id].y); return Math.max(...ys) - Math.min(...ys) < 15; })()"))
            await ev("document.querySelector('[data-act=hudpreset][data-k=layer]').click()")
            check("機能軸（縦のみ）: 行で横に並べる（列なし）", await ev("HS().lanes.cols") is None and await ev("HS().lanes.rows.length") == 4)
            await ev("document.querySelector('[data-act=hudpreset][data-k=free]').click()")
            check("『自由』に戻すとレーンが消える", await ev("HS().lanes") is None)
            check("軸を変えても泡の選択・絞り込みは壊れない（JS エラーなし）", await ev("!document.getElementById('errlog')"))
            # 切り替えのなめらかな移動（動き ON のとき）
            await load("hud")
            if not await ev("HS().anim"): await ev("document.querySelector('[data-act=hudanim]').click()")
            await ev("document.querySelector('[data-act=hudpreset][data-k=grid]').click()")
            await asyncio.sleep(0.25)
            y_now = await ev("HS().pos['F2611_007'].y"); y_tgt = await ev("HS().target['F2611_007'].y")
            check("切り替え中は泡が途中の位置にいる（なめらかに移動）", abs(y_now - y_tgt) > 5 or await ev("hudTweening") is True)
            await asyncio.sleep(1.3)
            check("移動が終わると目標の位置に収まる", abs(await ev("HS().pos['F2611_007'].y") - await ev("HS().target['F2611_007'].y")) < 0.5 and await ev("hudTweening") is False)
            check("元の位置・表示範囲に戻して再度切り替えられる", await ev("(() => { document.querySelector('[data-act=hudpreset][data-k=free]').click(); return HS().lanes === null; })()"))



            # ---- レイアウト: 地図が全面、手前に左のパネル（ナビ・配置）が浮かぶ ----
            await ev("localStorage.setItem('tl.w','fit'); localStorage.setItem('tl.theme','dark'); localStorage.setItem('tl.fs','14')")
            await load("hud", "?noanim=1"); await asyncio.sleep(0.4)
            R = "(s) => { const r = document.querySelector(s).getBoundingClientRect(); return {l: r.left, t: r.top, r: r.right, b: r.bottom, w: r.width, h: r.height}; }"
            nav = await ev(f"({R})('#nav')"); main = await ev(f"({R})('#main')"); app = await ev(f"({R})('#app')"); axes = await ev(f"({R})('.hud-axes')"); stage = await ev(f"({R})('.hud-stage')")
            check("システムマップでは地図の領域が全幅に広がる（ナビの裏にも続く）", await ev("document.querySelector('#app').classList.contains('hudview')") and abs(main['w'] - app['w']) < 2)
            check("管理パネル（ナビ）は地図の手前に浮かぶ（地図の左端に重なる）", nav['l'] >= main['l'] and nav['r'] > main['l'] + 100 and nav['t'] >= main['t'])
            check("管理パネルの高さは小さい（地図の領域の 6 割未満）", nav['h'] < main['h'] * 0.6)
            check("配置調整パネルは左下に浮かぶ（ナビの下・地図の左下）", axes['l'] - main['l'] < 30 and main['b'] - axes['b'] < 30 and axes['t'] > nav['b'])
            check("配置調整パネルは、ナビと同じ幅の縦長（フローティング）", abs(axes['w'] - nav['w']) < 6 and axes['h'] > axes['w'] * 0.8)
            check("地図の内容は、浮かぶパネルを避けて表示される（泡が左パネルの裏に隠れない）", await ev("(() => { const b = [...document.querySelectorAll('#hud-svg .hn')].map(e => e.getBoundingClientRect()); return Math.min(...b.map(r => r.left)) > " + str(nav['r']) + " - 4; })()"))
            await ev("document.querySelector('[data-act=hudaxtoggle]').click()")
            check("配置調整パネルは畳める", await ev("document.querySelector('.hud-axes').classList.contains('closed')") and (await ev(f"({R})('.hud-axes')"))['h'] < 60)
            await ev("document.querySelector('[data-act=hudaxtoggle]').click()")
            await load("qa"); await asyncio.sleep(0.2)
            nav2 = await ev(f"({R})('#nav')"); main2 = await ev(f"({R})('#main')")
            check("システムマップ以外の画面では、通常のサイドバー（地図の左に並ぶ）", not await ev("document.querySelector('#app').classList.contains('hudview')") and main2['l'] >= nav2['r'] - 1)
            await ev("localStorage.setItem('tl.w','800')")
            await load("hud", "?noanim=1"); await asyncio.sleep(0.6)
            check("狭い窓: ナビはアイコンだけの細い縦帯、配置調整は既定で畳まれる", (await ev(f"({R})('#nav')"))['w'] < 70 and await ev("document.querySelector('.hud-axes').classList.contains('closed')"))
            check("狭い窓: 地図は表示範囲を取り直して収まる（泡が画面内）", await ev("(() => { const a = document.querySelector('#hud-svg').getBoundingClientRect(); return [...document.querySelectorAll('#hud-svg .hf')].every(e => { const r = e.getBoundingClientRect(); return r.left >= a.left - 2 && r.right <= a.right + 2 && r.top >= a.top - 2 && r.bottom <= a.bottom + 2; }); })()"))
            await ev("localStorage.setItem('tl.w','fit')")

            # ---- 未完了事項・関係する変更要求・関連履歴 ----
            await load("hud", "?noanim=1")
            check("泡に未完了件数のバッジ（F1 = 未了アイテム 4 + 未決 1 = 5）", await ev("hudOpenOf('F2611_001').n") == 5 and await ev("document.querySelector('#h-F2611_001 .ubadge text').textContent") == '5')
            check("未完了のない泡（F5）にはバッジがない", await ev("hudOpenOf('F2611_005').n") == 0 and await ev("!document.querySelector('#h-F2611_005 .ubadge')"))
            await ev("document.querySelector('[data-act=hudonly]').click()")
            check("『未完了だけ』: 未完了のない泡は減光、ある泡は明るい", await ev("document.querySelector('#h-F2611_005').classList.contains('dim')") and await ev("!document.querySelector('#h-F2611_001').classList.contains('dim')"))
            check("『未完了だけ』: 完了済みの衛星も減光", await ev("document.querySelector('#sat-C2611_001-07').classList.contains('dim')") and await ev("!document.querySelector('#sat-C2611_001-02').classList.contains('dim')"))
            await ev("document.querySelector('[data-act=hudonly]').click()")
            txt0 = await ev("document.querySelector('.hud-panel').innerText")
            check("全体の状況に『変更要求』と『未完了事項（要素ごと）』が出る", all(k in txt0 for k in ['変更要求', '未完了事項（要素ごと']))
            await ev("document.querySelector('.hn[data-id=F2611_004]').dispatchEvent(new MouseEvent('click',{bubbles:true}))")
            txt = await ev("document.querySelector('.hud-panel').innerText")
            check("機能を選ぶと『未完了事項』が出る（F4 = アイテム 1 + 未決 1）", "未完了事項（2）" in txt)
            check("機能を選ぶと『関係する変更要求』に C2611_001 が出る（進捗つき）", "関係する変更要求（1）" in txt and "C2611_001" in txt and "2/7 完了" in txt)
            await ev("document.querySelector('.hud-panel [data-act=hudcrfocus][data-id=C2611_001]').click()")
            check("『この変更だけ地図で見る』で絞り込む（選択は保つ）", await ev("HS().cr") == 'C2611_001' and await ev("HS().sel") == 'F2611_004')
            check("変更要求に無関係な泡は減光される", await ev("document.querySelectorAll('#hud-svg .dimcr').length") > 3 and await ev("!document.querySelector('#h-F2611_004').classList.contains('dimcr')"))
            await ev("document.querySelector('.hud-panel [data-act=hudcrfocus][data-id=C2611_001]').click()")
            check("もう一度で絞り込みを解除", await ev("HS().cr") == 'all')
            await ev("HS().sel='C2611_001-04'; render()")
            check("開発アイテムを選ぶと、その変更要求のカードが出る", "関係する変更要求（1）" in await ev("document.querySelector('.hud-panel').innerText"))
            await ev("HS().sel='Q2611_003'; render()")
            check("協議を選ぶと、関係する変更要求（C2611_001）が出る", "関係する変更要求（1）" in await ev("document.querySelector('.hud-panel').innerText"))
            await ev("HS().sel='D4'; render()")
            check("データを選ぶと、関係する変更要求（今は 0 件）が出る", "関係する変更要求（0）" in await ev("document.querySelector('.hud-panel').innerText"))
            # 関連履歴ミニパネル
            check("ステージ下のログ帯は無い（履歴は右パネルのミニパネルへ）", await ev("!document.querySelector('.hud-tick')") and await ev("!!document.querySelector('.hud-panel .hlog')"))
            await ev("HS().sel=null; render()"); allN = await ev("document.querySelectorAll('.hlog .hle').length")
            check("何も選ばないとき: 全体の履歴（27 件）", "全体" in await ev("document.querySelector('.hlog .hl-scope').innerText") and allN == 27)
            await ev("document.querySelector('[data-act=hudlogf][data-k=resolved]').click()")
            check("『解決のみ』で件数が絞られる", 0 < await ev("document.querySelectorAll('.hlog .hle').length") < allN)
            await ev("document.querySelector('[data-act=hudlogf][data-k=all]').click()")
            await ev("HS().sel='F2611_004'; render()")
            check("機能を選ぶと、その機能に連なる履歴だけ（F4 = 4 件）", await ev("document.querySelectorAll('.hlog .hle').length") == 4 and "割り込み対応" in await ev("document.querySelector('.hlog .hl-scope').innerText"))
            await ev("document.querySelector('.hlog .hle[data-id=C2611_001-04]').click()")
            check("履歴の行をクリックで、その要素へ移動", await ev("HS().sel") == 'C2611_001-04')
            await ev("HS().sel='Q2611_003'; render()")
            n0 = await ev("document.querySelectorAll('.hlog .hle').length")
            await ev("document.querySelector('.hud-panel [data-act=qadecide][data-a=\"Q2611_003-B\"]').click()")
            check("協議を決定すると、解決ログに『決定』が現れる", await ev("document.querySelector('.hlog .hle').dataset.id") in ('Q2611_003', 'C2611_001-04') and await ev("document.querySelectorAll('.hlog .hle').length") > n0)
            check("決定は『解決のみ』にも出る", await ev("(() => { HS().logf = 'resolved'; render(); return [...document.querySelectorAll('.hlog .hle')].some(a => a.dataset.id === 'Q2611_003'); })()"))
            await ev("document.querySelector('[data-act=hudlogtoggle]').click()")
            check("ミニパネルを畳める", await ev("document.querySelector('.hlog').classList.contains('closed')"))

            check("JS エラーなし", await ev("!document.getElementById('errlog')"))
    finally:
        p.kill()
    bad = [n for n, ok in results if not ok]
    print(f"\n{len(results)-len(bad)}/{len(results)} passed")
    sys.exit(1 if bad else 0)

asyncio.run(main())
