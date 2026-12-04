async (page) => {
  const url = 'http://127.0.0.1:REPLACE_PORT';
  const headers = { Authorization: 'Bearer REPLACE_CAPABILITY' };
  const browser = page.context().browser();
  const contexts = [];
  let handled = 0;
  try {
    for (let i = 0; i < 3; i++) contexts.push(await browser.newContext());
    const pages = await Promise.all(contexts.map(context => context.newPage()));
    let populated = false;
    const stop = Date.now() + 48000;
    while (Date.now() < stop) {
      let response;
      try { response = await page.request.get(url + '/tasks', { headers, timeout: 2000 }); }
      catch { return { browserContexts: contexts.length, handled, brokerStopped: true }; }
      if (!response.ok()) return { brokerStatus: response.status(), handled };
      const { origin, tasks } = await response.json();
      if (!populated) {
        const statuses = await Promise.all(pages.map(async tab => (await tab.goto(origin + '/health', { timeout: 5000 }))?.status()));
        if (!statuses.every(status => status === 200)) return { navigation: statuses };
        populated = true;
      }
      if (tasks.length > 0) {
        const results = await Promise.all(tasks.map(async task => {
          try {
            const input = JSON.stringify(task.input ?? null);
            const value = await pages[task.index].evaluate('(' + task.fn + ')(' + input + ')');
            return { id: task.id, value };
          } catch (error) {
            return { id: task.id, error: task.name + ' (' + error.name + ')' };
          }
        }));
        const delivery = await page.request.post(url + '/results', { headers, data: results, timeout: 2500 });
        if (delivery.status() !== 204) return { deliveryStatus: delivery.status(), handled };
        handled += results.length;
      }
      await new Promise(resolve => setTimeout(resolve, 25));
    }
    return { browserContexts: contexts.length, handled, timedOut: true };
  } finally {
    await Promise.all(contexts.map(context => context.close()));
  }
}
