// 手順書の画像の作成（`TraceLoop.exe shots`）: 本物の窓の中で「はじめる」を手順どおりに操作し、要所で窓に PNG の保存を頼む（shots.capture）。
// 画面の DOM を直接操作する（OS のキー入力・デスクトップのスクリーンショットは使わない）。台帳なしの最初の起動から、取り込み・確認までを通す。
// 画像の名前は scripts/build-manual.py の手順書が参照する（名前を変えたら、そちらも直す）。
import type { BridgeClient } from './client.ts';
import { $, $$, setInput, sleep, until } from './selftest.ts';

export async function runShots(client: BridgeClient): Promise<void> {
  const names: string[] = [];
  const raw = client as unknown as { call(t: string, p: unknown): Promise<unknown> };
  /** 通知（トースト）は、その手順の説明に使うときだけ残す（keepToast）。ほかは、前の操作の通知が写り込まないよう消えるのを待つ */
  const cap = async (name: string, keepToast = false) => {
    if (!keepToast) { try { await until(() => $$('.toast').length === 0, '通知が消える', 6000); } catch { /* 消えなくても撮る */ } }
    await sleep(450);   // 描画と、開閉の動きが落ち着くのを待つ
    await raw.call('shots.capture', { name });
    names.push(name);
  };
  const click = (sel: string) => { const b = $<HTMLButtonElement>(sel); if (!b) throw new Error('ボタンがありません: ' + sel); b.click(); };
  let passed = false; let detail = '';
  try {
    await until(() => $('[data-testid=create-form]'), '台帳なしの最初の画面（新しいプロジェクトを作る）');
    await cap('01-start');

    click('[data-action=pick-source]');
    await until(() => $('[data-testid=picked-source]')?.textContent?.includes('MiniApp'), '選んだソースのフォルダ');
    await until(() => $<HTMLInputElement>('[data-field=system]')?.value === 'MiniApp', 'プロジェクト名の初期案');
    await cap('02-folder');

    await until(() => !$<HTMLButtonElement>('[data-action=wf-init]')!.disabled, '台帳を作れる');
    click('[data-action=wf-init]');
    await until(() => $('[data-panel=prompt]'), '台帳を作ると、指示の手順へ進む');
    await until(() => $('[data-testid=project] .pname')?.textContent === 'MiniApp', 'プロジェクトの帯');
    await until(() => ($<HTMLTextAreaElement>('[data-testid=prompt-text]')?.value ?? '').includes('MiniApp'), '作成の指示');
    await cap('03-prompt');

    click('[data-action=add-manual]');
    await until(() => $('[data-testid=manual-files]')?.textContent?.includes('影響個所メモ.md'), '追加した資料');
    setInput($<HTMLTextAreaElement>('[data-field=viewpoints]')!, '帳票（レポート）への影響も探す');
    await until(() => ($<HTMLTextAreaElement>('[data-testid=prompt-text]')?.value ?? '').includes('帳票'), '観点が指示に入る');
    await cap('04-manual');

    click('[data-action=copy-prompt]');
    await until(() => $('[data-action=copy-prompt]')?.textContent?.includes('✓'), 'コピーした印');
    await cap('05-copied', true);

    click('[data-kind=check]');
    await until(() => ($<HTMLTextAreaElement>('[data-testid=prompt-text]')?.value ?? '').includes('点検の指示'), '点検の指示');
    await cap('06-check-prompt');

    click('[data-action=to-check]');
    await until(() => $('[data-panel=check]'), '検査の手順');
    await cap('07-check-empty');

    click('[data-action=pick-package]');   // 1 回目: エラーのあるファイル
    const bad = await until(() => $('[data-testid=check-result]'), '検査の結果（エラーあり）');
    if (bad.getAttribute('data-importable') !== '0') throw new Error('エラーのあるファイルが取り込める判定になっています');
    await cap('08-check-error');

    click('[data-action=pick-package]');   // 2 回目: 直したファイル
    await until(() => $('[data-testid=check-result]')?.getAttribute('data-importable') === '1', '検査の結果（取り込める）');
    await cap('09-check-ok');

    click('[data-action=to-import]');
    await until(() => $('[data-testid=step-import]'), '取り込みの手順');
    await cap('10-import');

    click('[data-action=wf-import]');
    await until(() => $('[data-testid=step-done]'), '確かめるの手順');
    await cap('11-done', true);

    click('[data-action=done-overview]');
    await until(() => $('[data-testid=overview]'), '台帳の概要');
    await until(() => $('[data-testid=sweep-summary]'), '点検の要約');
    await cap('12-overview');

    $('[data-nav=map]')!.click();
    await until(() => { const b = $$('svg .bubble[data-node]'); return b.length ? b : null; }, '地図の泡');
    await sleep(600);
    await cap('13-map');

    $('[data-nav=discussions]')!.click();
    await until(() => $('[data-testid=discussions]'), '未決一覧');
    await until(() => $$('[data-list=talks] .row').length > 0, '協議の行');
    await cap('14-discussions');
    passed = true; detail = `${names.length} 枚`;
  } catch (e) {
    detail = e instanceof Error ? e.message : String(e);
  }
  try { await raw.call('selftest.report', { passed, steps: [{ name: 'shots', ok: passed, detail }], names }); } catch { /* 報告できなければホストが時間切れにする */ }
}
