import { defineConfig } from 'vitepress'

// 站点根 = site/；正文 Markdown 与本文件同级。
// 本教程只讲「怎么用好 ShadowEmpire.Sim」，不收录 docs/engine/ 的引擎开发文档，
// 两者互为「教学 / 参考」。

export default defineConfig({
  lang: 'zh-CN',
  title: 'ShadowEmpire.Sim 教学文档',
  description:
    '确定性、可重放、无渲染的世界模拟内核 —— 面向调用方开发者与新成员的入门教程',
  cleanUrls: true,
  lastUpdated: true,
  metaChunk: true,
  ignoreDeadLinks: false,

  // Markdown 侧：标题锚点、代码块复制、容器提示统一行为
  markdown: {
    lineNumbers: false,
    theme: {
      light: 'github-light',
      dark: 'github-dark',
    },
  },

  themeConfig: {
    logo: { src: '/logo.svg', alt: 'ShadowEmpire.Sim' },
    siteTitle: 'ShadowEmpire.Sim 教学文档',

    nav: [
      { text: '开始', link: '/tutorial/00-orientation' },
      { text: '案例', link: '/case/coalhill' },
      { text: '接缝速查', link: '/appendix/seams' },
    ],

    sidebar: [
      {
        text: '开始',
        items: [
          { text: '课程导引', link: '/' },
          { text: '第 0 课 · 这是什么', link: '/tutorial/00-orientation' },
        ],
      },
      {
        text: '第一部分 · 建立心智模型',
        items: [
          { text: '第 1 课 · 三大系统与六阶段循环', link: '/tutorial/01-mental-model' },
          { text: '第 2 课 · 第一次装配', link: '/tutorial/02-first-assembly' },
        ],
      },
      {
        text: '第二部分 · 逐层拆解',
        items: [
          { text: '第 3 课 · 事件三段管道', link: '/tutorial/03-event-pipeline' },
          { text: '第 4 课 · 消息与感知', link: '/tutorial/04-message-perception' },
          { text: '第 5 课 · 世界状态与因果链', link: '/tutorial/05-world-state' },
          { text: '第 6 课 · 决策层', link: '/tutorial/06-decision' },
          { text: '第 7 课 · 条件系统', link: '/tutorial/07-conditions' },
        ],
      },
      {
        text: '第三部分 · 用好它',
        items: [
          { text: '第 8 课 · 确定性', link: '/tutorial/08-determinism' },
          { text: '第 9 课 · 接缝清单', link: '/tutorial/09-seams-checklist' },
          { text: '第 10 课 · 动手扩展', link: '/tutorial/10-extend' },
          { text: '第 11 课 · 测试纪律', link: '/tutorial/11-testing' },
          { text: '第 12 课 · 陷阱清单', link: '/tutorial/12-pitfalls' },
        ],
      },
      {
        text: '案例',
        items: [{ text: '煤山那一夜（可运行 Demo）', link: '/case/coalhill' }],
      },
      {
        text: '附录',
        items: [
          { text: '术语表', link: '/appendix/glossary' },
          { text: '接缝速查表', link: '/appendix/seams' },
          { text: '常见命令', link: '/appendix/commands' },
        ],
      },
    ],

    outline: { level: [2, 3], label: '本页目录' },

    search: {
      provider: 'local',
      options: {
        detailedView: true,
      },
    },

    docFooter: { prev: '上一课', next: '下一课' },
    lastUpdated: { text: '最后更新' },
    returnToTopLabel: '回到顶部',
    sidebarMenuLabel: '目录',
    darkModeSwitchLabel: '主题',

    footer: {
      message: '教学文档 · 引擎语义以源码为准，冲突时以 <code>ShadowEmpire.Sim/*.cs</code> 为准。',
      copyright: 'ShadowEmpire.Sim · 确定性 / 可重放 / 无渲染',
    },
  },
})
