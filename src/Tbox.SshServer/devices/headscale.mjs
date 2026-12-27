// Only the server can use the local Headscale admin API. No proxying arbitrary
// methods or paths, and never follow redirects with the management credential.
export function openHeadscale({ endpoint, apiKey, userId, controlUrl }) {
  const local = new URL(endpoint);
  if (local.origin !== endpoint || local.protocol !== 'http:' || local.hostname !== '127.0.0.1' ||
      !apiKey || typeof userId !== 'string' || !/^[1-9]\d*$/.test(userId) ||
      new URL(controlUrl).origin !== controlUrl || !controlUrl.startsWith('https://')) {
    throw Error('Invalid Headscale settings');
  }

  async function api(path, method = 'GET', body) {
    const response = await fetch(endpoint + '/api/v1/' + path, {
      method, redirect: 'error', signal: AbortSignal.timeout(5000),
      headers: { authorization: 'Bearer ' + apiKey, 'content-type': 'application/json' },
      body: body && JSON.stringify(body),
    });
    if (method === 'DELETE' && response.status === 404) return;
    if (!response.ok) throw Error('Headscale unavailable');
    if (method !== 'DELETE') return response.json();
  }

  return {
    controlUrl,
    async issue(expires) {
      const { preAuthKey } = await api('preauthkey', 'POST', {
        user: userId, expiration: new Date(expires).toISOString(), reusable: false, ephemeral: false,
      });
      if (!preAuthKey?.key || !preAuthKey.id || preAuthKey.reusable || preAuthKey.used ||
          preAuthKey.ephemeral || String(preAuthKey.user?.id) !== userId) throw Error('Invalid enrollment');
      return { id: String(preAuthKey.id), key: preAuthKey.key };
    },
    async nodes() {
      const { nodes } = await api('node');
      return (nodes ?? []).filter(n => String(n.user?.id) === userId && n.preAuthKey?.id &&
        (!n.expiry || n.expiry.startsWith('0001-') || Date.parse(n.expiry) > Date.now()))
        .map(n => ({
          id: String(n.id), keyId: String(n.preAuthKey.id), online: n.online === true,
          address: n.ipAddresses?.find(ip => ip.startsWith('100.')), lastSeen: n.lastSeen,
        }));
    },
    async remove(id) {
      if (!/^[1-9]\d*$/.test(id)) throw Error('Invalid node ID');
      await api('node/' + id, 'DELETE');
    },
  };
}
