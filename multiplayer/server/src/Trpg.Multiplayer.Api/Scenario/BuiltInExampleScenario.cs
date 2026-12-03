using System.Text;

namespace Trpg.Multiplayer.Api.Scenario;

/// <summary>
/// Server-side original multi-scene Chinese CoC 7e example scenario.
/// Hidden keeper notes and private clue text live strictly on the server and are never bundled in client code.
/// </summary>
public static class BuiltInExampleScenario
{
    public const string ScenarioId = "clocktower-bell-case";
    public const int Version = 1;

    public const string RawJson = """
{
  "schemaVersion": 1,
  "scenarioId": "clocktower-bell-case",
  "version": 1,
  "title": "静默钟楼的第七声",
  "system": "coc7",
  "metadata": {
    "era": "1920s",
    "difficulty": "普通",
    "themes": ["钟楼怪谈", "电报谜案", "失败前进"],
    "estimatedMinutes": 90,
    "recommendedSkills": ["spot_hidden", "library_use", "mechanical_repair", "psychology"]
  },
  "briefing": {
    "subtitle": "停摆半年的主钟与午夜七响",
    "era": "1929 年冬，江北旧邮电总局钟楼",
    "playerRole": "你们受邮电总局稽查科委托，在封楼检修前查明停摆主钟为何在午夜连续敲响七声，并确认失踪技师周砚的下落。",
    "premise": "三日前，负责看守旧钟楼的老技师周砚在交接班后失去音讯。此后每逢午夜，早已拆去摆锤的顶层主钟竟准时敲响七声，令周边街区流言四起。",
    "knownFacts": [
      "旧邮电总局钟楼已停用半年，仅留一名值班话务员看守一楼。",
      "主钟的顶层检修门平日从内侧落栓，常规钥匙无法直接推开。",
      "今夜大雪将封锁渡口，调查员必须在天明前带回明确结论或及时撤离。"
    ],
    "objectives": [
      "查明停摆主钟发出七声钟响的真实原因。",
      "寻找失踪技师周砚留下的线索或本人下落。",
      "在事态失控前做出封存、平息或撤离决断。"
    ],
    "opening": "晚上 10:15，雪粒敲打着旧邮电总局的铁栅门。门厅内只亮着一盏昏黄的台灯，空气里弥漫着机油与潮湿煤烟的气味。",
    "contentNote": "本模组支持无成功检定的失败前进路线，玩家提要不含剧透。"
  },
  "keeperGuide": "【仅服务端秘密】工务领班何明远私下替走私商借用钟楼旧电报线传递加密行情，并在顶层主钟架设了一枚掺有异质陨铁的共振摆锤。周砚发现摆锤会在特定电报频率下引发低频共鸣并诱发幻听，于是反锁检修门试图拆解装置，却因共振过载晕倒在齿轮室内。若调查员未能通过任何检定，仍可通过盘旋楼梯的无条件撤离出口进入失败结局。",
  "initialSceneId": "tower-foyer",
  "publicEvents": [
    {
      "eventId": "ev-gears-unlocked",
      "label": "齿轮室门栓开启",
      "publicSummary": "通往顶层齿轮室的检修门已经解锁，可以进入主钟内部。"
    },
    {
      "eventId": "ev-ledger-exposed",
      "label": "秘密电报底稿曝光",
      "publicSummary": "藏在值班室夹层里的加密电报底稿已公之于众，足以追查幕后经手人。"
    }
  ],
  "scenes": [
    {
      "sceneId": "tower-foyer",
      "title": "钟楼门厅",
      "publicDescription": "拱形石门内寒气逼人，柜台上摊着一本边角卷曲的值班日志。西侧木门通往一楼电报室，东侧铁门后是向上延伸的盘旋楼梯。",
      "isEnding": false,
      "keeperNotes": "【仅服务端秘密】日志被林澄撕去三日前的夜班记录页，撕口处仍留有领班何明远的蓝墨水压痕。",
      "npcs": [
        {
          "npcId": "npc-clerk-lin",
          "name": "值班话务员林澄",
          "publicDescriptor": "裹着旧棉大衣的年轻话务员，神情疲惫，手指不时摩挲柜台边缘。",
          "attitude": "紧张戒备",
          "keeperNotes": "【仅服务端秘密】林澄见过何明远搬运沉重木箱上楼，因害怕丢掉工作而把加密底稿塞进了柜台夹层。"
        }
      ],
      "actions": [
        {
          "actionId": "inspect-logbook",
          "label": "细查柜台值班日志",
          "skillId": "spot_hidden",
          "difficulty": "regular",
          "privateClueReward": {
            "clueId": "clue-torn-log",
            "title": "撕裂的值班日志压痕",
            "text": "你在被撕去页的背面辨认出复写压痕：三日前子夜，有人签收了一箱标注为『镇流共振器』的私货，并单独登上了钟楼顶层。"
          }
        },
        {
          "actionId": "question-lin",
          "label": "观察并追问话务员林澄",
          "skillId": "psychology",
          "difficulty": "hard",
          "privateClueReward": {
            "clueId": "clue-lin-fear",
            "title": "林澄隐瞒的夜班目击",
            "text": "你看出林澄并非畏惧鬼神，而是畏惧工务领班报复。他低声承认，当晚曾看见两份未登记的加密电报底稿被塞进柜台暗格。"
          },
          "grantsPublicEventId": "ev-ledger-exposed"
        }
      ],
      "exits": [
        {
          "exitId": "foyer-to-telegraph",
          "label": "进入一楼电报室",
          "targetSceneId": "telegraph-room",
          "requiredPublicEventIds": []
        },
        {
          "exitId": "foyer-to-stairwell",
          "label": "沿盘旋楼梯上行",
          "targetSceneId": "clock-stairwell",
          "requiredPublicEventIds": []
        }
      ]
    },
    {
      "sceneId": "telegraph-room",
      "title": "一楼电报室",
      "publicDescription": "三台发报机静静排列在长桌边，穿孔纸带散落在地。靠墙配电箱发出微弱电流嗡鸣，有一根新接的粗铜线顺着穿线管直通楼上。",
      "isEnding": false,
      "keeperNotes": "【仅服务端秘密】穿孔纸带中藏着齿轮室备用门栓的复位步骤，任何调查员读懂纸带即可解锁检修门。",
      "npcs": [
        {
          "npcId": "npc-foreman-he",
          "name": "工务领班何明远",
          "publicDescriptor": "身材魁梧的领班正整理工具箱，声称只是奉命检查防冻线路。",
          "attitude": "敷衍冷淡",
          "keeperNotes": "【仅服务端秘密】何明远并不知道异质陨铁摆锤会引发精神异象，只担心走私电报线路败露。"
        }
      ],
      "actions": [
        {
          "actionId": "decode-tape",
          "label": "比对散落的穿孔纸带与维护册",
          "skillId": "library_use",
          "difficulty": "regular",
          "privateClueReward": {
            "clueId": "clue-cipher-strip",
            "title": "维护册里的检修口令",
            "text": "维护册夹页记录了老式联动门栓的拉杆顺序：在楼梯夹层下拉配重链两次，即可松开顶层齿轮室的防误锁栓。"
          },
          "grantsPublicEventId": "ev-gears-unlocked"
        },
        {
          "actionId": "check-relay",
          "label": "检查配电箱与改装铜线",
          "skillId": "electrical_repair",
          "difficulty": "hard",
          "privateClueReward": {
            "clueId": "clue-copper-coil",
            "title": "异常谐振接线",
            "text": "改装铜线并未接入照明回路，而是把午夜定频电报脉冲直接导入了主钟顶层的电磁击锤。"
          }
        }
      ],
      "exits": [
        {
          "exitId": "telegraph-to-foyer",
          "label": "返回钟楼门厅",
          "targetSceneId": "tower-foyer",
          "requiredPublicEventIds": []
        },
        {
          "exitId": "telegraph-to-stairwell",
          "label": "前往盘旋楼梯",
          "targetSceneId": "clock-stairwell",
          "requiredPublicEventIds": []
        }
      ]
    },
    {
      "sceneId": "clock-stairwell",
      "title": "盘旋楼梯与钟室夹层",
      "publicDescription": "铸铁阶梯蜿蜒而上，风雪从百叶窗缝隙灌入。夹层尽头是一扇厚重的铁皮检修门，门后隐约传来金属受振的低沉嗡响；另一侧则是通往楼外消防铁梯的撤离口。",
      "isEnding": false,
      "keeperNotes": "【仅服务端秘密】即便玩家没有在电报室解出拉杆顺序，也可以在夹层通过机械维修强行复位门栓，或选择无条件撤离路线进入失败结局。",
      "npcs": [],
      "actions": [
        {
          "actionId": "listen-chime",
          "label": "贴近检修门辨听内部动静",
          "skillId": "listen",
          "difficulty": "regular",
          "privateClueReward": {
            "clueId": "clue-hollow-wall",
            "title": "门后的喘息与共振节拍",
            "text": "除了每隔七秒一次的金属低鸣，你还听见门后有人微弱地敲击铁管求救，说明周砚仍然活着。"
          }
        },
        {
          "actionId": "pry-hatch",
          "label": "利用配重链复位检修门栓",
          "skillId": "mechanical_repair",
          "difficulty": "hard",
          "privateClueReward": {
            "clueId": "clue-brass-key",
            "title": "卡在齿槽内的黄铜扳手",
            "text": "你拨开联动齿槽，取出一把刻有『周』字的黄铜扳手，顶层检修门的锁舌随之弹开。"
          },
          "grantsPublicEventId": "ev-gears-unlocked"
        }
      ],
      "exits": [
        {
          "exitId": "stairwell-to-foyer",
          "label": "退回钟楼门厅",
          "targetSceneId": "tower-foyer",
          "requiredPublicEventIds": []
        },
        {
          "exitId": "stairwell-to-gears",
          "label": "推开检修门进入顶层齿轮室",
          "targetSceneId": "gear-chamber",
          "requiredPublicEventIds": ["ev-gears-unlocked"]
        },
        {
          "exitId": "stairwell-to-failure-ending",
          "label": "沿消防铁梯撤离钟楼",
          "targetSceneId": "ending-silent-retreat",
          "requiredPublicEventIds": []
        }
      ]
    },
    {
      "sceneId": "gear-chamber",
      "title": "顶层齿轮室",
      "publicDescription": "巨大的黄铜齿轮组笼罩在寒雾里，一枚色泽暗沉的陌生金属摆锤正自行微微颤动。老技师周砚靠坐在主轴旁，脸色苍白但神志尚清。",
      "isEnding": false,
      "keeperNotes": "【仅服务端秘密】进入齿轮室后，无论玩家是否继续进行高难检定，都可选择直接锁死摆锤救人撤离，或在已曝光底稿的情况下封存全部物证。",
      "npcs": [
        {
          "npcId": "npc-keeper-zhou",
          "name": "失踪技师周砚",
          "publicDescriptor": "满手油污的年迈技师，紧握着一卷拆解草图，呼吸急促。",
          "attitude": "急切求助",
          "keeperNotes": "【仅服务端秘密】周砚亲眼见过陌生摆锤在无电状态下仍保持七声节拍，恳求调查员彻底封存它。"
        }
      ],
      "actions": [
        {
          "actionId": "halt-pendulum",
          "label": "拆解并隔离异质共振摆锤",
          "skillId": "mechanical_repair",
          "difficulty": "extreme",
          "privateClueReward": {
            "clueId": "clue-resonance-core",
            "title": "异质陨铁共振芯",
            "text": "摆锤内嵌着一块刻满螺旋细纹的冰冷黑石，即便脱离齿轮传动，指尖仍能感到七拍一循环的脉动。"
          }
        },
        {
          "actionId": "calm-zhou",
          "label": "安抚周砚并询问事发经过",
          "skillId": "persuade",
          "difficulty": "regular",
          "privateClueReward": {
            "clueId": "clue-zhou-testimony",
            "title": "周砚的完整证词",
            "text": "周砚交代是何明远三天前带人装上这枚怪异摆锤，自己在拆解时被低频钟声震晕在齿轮室内。"
          }
        }
      ],
      "exits": [
        {
          "exitId": "gears-to-resolved-ending",
          "label": "卡死主钟齿轮并护送周砚脱险",
          "targetSceneId": "ending-bell-silenced",
          "requiredPublicEventIds": []
        },
        {
          "exitId": "gears-to-partial-ending",
          "label": "结合加密底稿封存钟室物证",
          "targetSceneId": "ending-evidence-sealed",
          "requiredPublicEventIds": ["ev-ledger-exposed"]
        },
        {
          "exitId": "gears-to-failure-ending",
          "label": "放弃处置主钟并紧急撤离",
          "targetSceneId": "ending-silent-retreat",
          "requiredPublicEventIds": []
        }
      ]
    },
    {
      "sceneId": "ending-bell-silenced",
      "title": "结局：归于沉寂的发条",
      "publicDescription": "主钟齿轮在铁楔卡入的瞬间彻底停转，寒夜恢复了应有的寂静。你们扶着周砚走下雪中的台阶，午夜的第七声再也没有响起。",
      "isEnding": true,
      "endingOutcome": "resolved",
      "endingSummary": "调查员成功制止了钟楼异响并救出周砚，停摆的主钟回归静默。",
      "keeperNotes": "【仅服务端秘密】圆满解决结局；那枚异质摆锤的来源可作为后续战役伏笔。",
      "npcs": [],
      "actions": [],
      "exits": []
    },
    {
      "sceneId": "ending-evidence-sealed",
      "title": "结局：封存的午夜电文",
      "publicDescription": "稽查科依据你们带出的加密电报底稿与钟室记录连夜查封了旧钟楼，涉案人员被带走问话，而那段无法解释的共振节拍被记入了机密卷宗。",
      "isEnding": true,
      "endingOutcome": "partial",
      "endingSummary": "秘密电报案与非法改装得以查封，但异质摆锤背后的真正来源仍留待追查。",
      "keeperNotes": "【仅服务端秘密】阶段性封存结局；走私线落网但神秘学隐患尚未彻底清除。",
      "npcs": [],
      "actions": [],
      "exits": []
    },
    {
      "sceneId": "ending-silent-retreat",
      "title": "结局：未竟的第七声",
      "publicDescription": "雪夜风势骤紧，你们未能在午夜前解开顶层齿轮室的秘密，只得沿消防铁梯撤出钟楼。身后远远传来沉闷的七声钟响，在江北的雪雾里久久不散。",
      "isEnding": true,
      "endingOutcome": "failure",
      "endingSummary": "调查员平安撤离，但钟楼异响与失踪谜团未能当场解决，案件被迫延期封锁。",
      "keeperNotes": "【仅服务端秘密】显式失败前进结局；确保零成功检定时调查依然能够完整收束。",
      "npcs": [],
      "actions": [],
      "exits": []
    }
  ]
}
""";

    public static byte[] GetUtf8Bytes() => Encoding.UTF8.GetBytes(RawJson);

    public static ScenarioPackage LoadValidatedPackage(DateTimeOffset? importedAtUtc = null, Guid? importedByPlayerId = null)
    {
        var parsed = ScenarioJsonImporter.ParseAndValidate(GetUtf8Bytes());
        if (!parsed.IsSuccess || parsed.Ref is null || parsed.Definition is null)
        {
            throw new InvalidOperationException(
                $"Built-in example scenario failed validation: {parsed.Error?.Code} at {parsed.Error?.Path} ({parsed.Error?.Message}).");
        }

        return new ScenarioPackage(
            parsed.Ref,
            parsed.Definition,
            importedAtUtc ?? DateTimeOffset.UnixEpoch,
            importedByPlayerId);
    }
}
