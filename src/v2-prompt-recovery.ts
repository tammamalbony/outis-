/** Keep the exact prompt from an earlier recording attempt across upgrades/retries. */
export function promptContentForRecord(proposed:string, saved?:{body?:Record<string,unknown>}):string {
  if (!saved?.body) return proposed;
  const content=saved.body.content;
  if(typeof content!=='string'||!content.trim())throw new Error('Saved prompt request is invalid. Reconcile before sending.');
  return content;
}

export async function requireMatchingPrompt(content:string, expected:string, hash:(text:string)=>Promise<string>):Promise<void> {
  if(await hash(content)!==expected)throw new Error('Saved prompt does not match the server record. Reconcile before sending.');
}
