// 型の検査(実行しない。tsc --noEmit で確かめる)。契約の型が画面側で実際に効いていること:
// 間違った呼び方は @ts-expect-error の行でコンパイルエラーになる(エラーが出なければ、ここが逆にエラー)。
import { BridgeClient } from '../src/client.ts';
import type { Transport } from '../src/client.ts';

declare const t: Transport;
const c = new BridgeClient(t);

export async function ok() {
  const r = await c.call('typed', { name: 'A', count: 2 });
  const g: string = r.greeting;
  void g;
  await c.call('slow', { steps: 3 }, { onProgress: (p) => { const d: number = p.done; void d; } });
}
export async function ng() {
  // @ts-expect-error name は string
  await c.call('typed', { name: 1 });
  // @ts-expect-error 必須の name が無い
  await c.call('typed', {});
  // @ts-expect-error 未知のキー
  await c.call('typed', { name: 'A', extra: 1 });
  // @ts-expect-error 登録されていない type
  await c.call('no-such-type', {});
  const r = await c.call('typed', { name: 'A' });
  // @ts-expect-error 結果に無い項目
  r.nope;
}
