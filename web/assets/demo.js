/* MailDog 官网演示窗口：纯前端假数据，点不动就保持第一屏静态样子 */
(function () {
  'use strict';

  var demo = document.getElementById('demo');
  var list = document.getElementById('demo-list');
  var reader = document.getElementById('demo-reader');
  if (!demo || !list || !reader) return;

  var data = {
    inbox: [
      {
        from: '林晗',
        subject: '设计稿第三版今天下午发你',
        time: '10:24',
        unread: true,
        body: [
          '改了三处：左栏收窄到 186，列表行高按你说的调到 10，选中态换成偏蓝的底。',
          '下午三点前发你，顺便把暗色下的对比度也贴一张。'
        ]
      },
      {
        from: '陈会计',
        subject: '本周发票已开，注意查收',
        time: '09:05',
        unread: true,
        body: [
          '这周的两张发票开好了，PDF 在附件里。',
          '抬头还是上次那个，有问题直接回这封。'
        ]
      },
      {
        from: '老周',
        subject: 'Re: 周末露营清单',
        time: '昨天',
        unread: false,
        body: [
          '天幕我带，炉子你带。营地在山脚下，晚上十点关门，别卡点。',
          '孩子那边我多带一床被子。'
        ]
      }
    ],
    sent: [
      {
        from: '发给我自己',
        subject: '把报价单发给客户',
        time: '昨天',
        unread: false,
        body: ['报价单已发，抄送了财务。', '等对方确认型号，再走合同。']
      }
    ],
    draft: [
      {
        from: '草稿',
        subject: '周末的安排',
        time: '周一',
        unread: false,
        body: ['周五下午三点到，晚饭在楼下那家小馆，地址我发你。']
      }
    ]
  };

  var current = { folder: 'inbox', index: 0 };

  function el(tag, cls, text) {
    var node = document.createElement(tag);
    if (cls) node.className = cls;
    if (text) node.textContent = text;
    return node;
  }

  function renderList() {
    list.textContent = '';
    var rows = data[current.folder] || [];

    if (!rows.length) {
      list.appendChild(el('p', 'demo-empty', '这个文件夹是空的，切回收件箱看看。'));
      return;
    }

    rows.forEach(function (row, index) {
      var button = el('button', 'demo-row');
      button.type = 'button';
      button.setAttribute('role', 'listitem');
      if (index === current.index) button.classList.add('is-active');
      if (row.unread) button.classList.add('is-unread');

      var top = el('div', 'demo-row-top');
      top.appendChild(el('span', null, row.from));
      top.appendChild(el('span', null, row.time));
      button.appendChild(top);
      button.appendChild(el('p', 'demo-row-sub', row.subject));

      button.addEventListener('click', function () {
        current.index = index;
        renderList();
        renderReader();
      });

      list.appendChild(button);
    });
  }

  function renderReader() {
    reader.textContent = '';
    var rows = data[current.folder] || [];
    var row = rows[current.index];

    if (!row) {
      reader.appendChild(el('p', 'demo-empty', '左边挑一封看看。'));
      return;
    }

    reader.appendChild(el('h3', null, row.subject));

    var from = el('div', 'demo-from');
    from.appendChild(el('span', 'demo-avatar', row.from.slice(0, 1)));
    var who = el('span', null, row.from + ' · ' + row.time);
    from.appendChild(who);
    reader.appendChild(from);

    var text = el('div', 'demo-text');
    row.body.forEach(function (line) { text.appendChild(el('p', null, line)); });
    reader.appendChild(text);
  }

  document.querySelectorAll('[data-folder]').forEach(function (button) {
    button.addEventListener('click', function () {
      current.folder = button.getAttribute('data-folder');
      current.index = 0;
      document.querySelectorAll('[data-folder]').forEach(function (other) {
        other.classList.toggle('is-active', other === button);
      });
      renderList();
      renderReader();
    });
  });

  var themeButton = demo.querySelector('[data-demo-theme]');
  if (themeButton) {
    themeButton.addEventListener('click', function () {
      var dark = demo.classList.toggle('is-dark');
      themeButton.textContent = dark ? '浅色' : '深色';
    });
  }

  var panel = document.getElementById('demo-compose');
  var hint = document.getElementById('demo-hint');
  var composeOpen = demo.querySelector('[data-demo-compose]');
  var composeClose = demo.querySelector('[data-demo-close]');

  if (composeOpen && panel) {
    composeOpen.addEventListener('click', function () {
      panel.hidden = false;
      if (hint) hint.textContent = '';
    });
  }

  if (composeClose && panel) {
    composeClose.addEventListener('click', function () { panel.hidden = true; });
  }

  if (panel) {
    panel.addEventListener('submit', function (event) {
      event.preventDefault();
      if (hint) hint.textContent = '已放进发件箱，10 秒内可以撤回。';
    });
  }

  renderList();
  renderReader();
})();
