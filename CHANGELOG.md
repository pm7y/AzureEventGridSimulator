# Changelog

## [6.2.0](https://github.com/pm7y/AzureEventGridSimulator/compare/6.1.3...6.2.0) (2026-12-30)


### Features

* support custom headers on webhook deliveries ([#393](https://github.com/pm7y/AzureEventGridSimulator/issues/393)) ([0bd66f3](https://github.com/pm7y/AzureEventGridSimulator/commit/0bd66f3c531ca51696310505f14ecf1406f9900f))


### Bug Fixes

* **dashboard:** open events whatever their ID contains ([#392](https://github.com/pm7y/AzureEventGridSimulator/issues/392)) ([e44063d](https://github.com/pm7y/AzureEventGridSimulator/commit/e44063df5b992dd2ba658be0ca325c8130508c4c))
* **dashboard:** update DOMPurify to 3.5.1 ([#389](https://github.com/pm7y/AzureEventGridSimulator/issues/389)) ([4979b54](https://github.com/pm7y/AzureEventGridSimulator/commit/4979b54da595eec06e11115c89a6d2445ecf5e68))
* reject events that can't be delivered ([#400](https://github.com/pm7y/AzureEventGridSimulator/issues/400)) ([8f50635](https://github.com/pm7y/AzureEventGridSimulator/commit/8f50635eade7eb097dd94f28c65c90ef2c2d6147))


### Dependencies

* **actions:** bump the actions group with 4 updates ([#398](https://github.com/pm7y/AzureEventGridSimulator/issues/398)) ([f056707](https://github.com/pm7y/AzureEventGridSimulator/commit/f056707f043e79ae622f75eca0a06114499da695))
* **nuget:** bump MessagePack to 4.1.2 and Meziantou.Analyzer to 3.0.362 ([#401](https://github.com/pm7y/AzureEventGridSimulator/issues/401)) ([635097c](https://github.com/pm7y/AzureEventGridSimulator/commit/635097c3387493e9aadb80d4192f3d2b739a1ffe))
* **nuget:** Bump the minor-and-patch group with 4 updates ([#399](https://github.com/pm7y/AzureEventGridSimulator/issues/399)) ([0f14cd7](https://github.com/pm7y/AzureEventGridSimulator/commit/0f14cd7a7c4082938503fce92fd5e8699d6e7160))

## [6.1.3](https://github.com/pm7y/AzureEventGridSimulator/compare/6.1.2...6.1.3) (2026-12-23)


### Bug Fixes

* **aspire:** stop AppHosts on .NET 9 crashing at startup ([#388](https://github.com/pm7y/AzureEventGridSimulator/issues/388)) ([320ba50](https://github.com/pm7y/AzureEventGridSimulator/commit/320ba50dfb40c40e4b529d7c425a0ee2691f4c68))
* **dashboard:** stop fast deliveries showing as pending forever ([#386](https://github.com/pm7y/AzureEventGridSimulator/issues/386)) ([84b46ee](https://github.com/pm7y/AzureEventGridSimulator/commit/84b46ee0e44256b10c6c5eb9aca39c6941f63793))

## [6.1.2](https://github.com/pm7y/AzureEventGridSimulator/compare/6.1.1...6.1.2) (2026-12-23)


### Bug Fixes

* **auth:** accept SAS tokens with a date expiry ([b2fb633](https://github.com/pm7y/AzureEventGridSimulator/commit/b2fb633437a215b6085956cbc645dc28b703f5b4))
* **delivery:** only convert ISO 8601 dates in delivery properties ([b2fb633](https://github.com/pm7y/AzureEventGridSimulator/commit/b2fb633437a215b6085956cbc645dc28b703f5b4))
* **delivery:** stop a hung webhook holding up other subscribers ([b2fb633](https://github.com/pm7y/AzureEventGridSimulator/commit/b2fb633437a215b6085956cbc645dc28b703f5b4))
* **delivery:** stop promptly when a broker doesn't answer ([#385](https://github.com/pm7y/AzureEventGridSimulator/issues/385)) ([a8bc52c](https://github.com/pm7y/AzureEventGridSimulator/commit/a8bc52cd199c9800b512606143314317a226fc65))
* **validation:** retry the subscription handshake like Azure does ([b2fb633](https://github.com/pm7y/AzureEventGridSimulator/commit/b2fb633437a215b6085956cbc645dc28b703f5b4))


### Dependencies

* **nuget:** Bump the minor-and-patch group with 3 updates ([#381](https://github.com/pm7y/AzureEventGridSimulator/issues/381)) ([11e4a4b](https://github.com/pm7y/AzureEventGridSimulator/commit/11e4a4b232b1578b1959fea53d03fbccbb7b7bd8))

## [6.1.1](https://github.com/pm7y/AzureEventGridSimulator/compare/6.1.0...6.1.1) (2026-12-15)


### Bug Fixes

* **docker:** apply Alpine security updates and scan the image with Grype ([#379](https://github.com/pm7y/AzureEventGridSimulator/issues/379)) ([e50923d](https://github.com/pm7y/AzureEventGridSimulator/commit/e50923dedd7bbf8c2bd5accd1e6368e0b4eeed29))


### Dependencies

* **actions:** bump danielpalme/ReportGenerator-GitHub-Action from 5.5.12 to 5.6.0 in the actions group ([#349](https://github.com/pm7y/AzureEventGridSimulator/issues/349)) ([48a65bd](https://github.com/pm7y/AzureEventGridSimulator/commit/48a65bdc4f89b558ee804b6367efd58ac59a59b2))
* **actions:** bump the actions group with 3 updates ([#364](https://github.com/pm7y/AzureEventGridSimulator/issues/364)) ([5bed988](https://github.com/pm7y/AzureEventGridSimulator/commit/5bed988379e86053e63dccd8b86e2b8a0ebc7717))
* **actions:** bump the actions group with 4 updates ([#362](https://github.com/pm7y/AzureEventGridSimulator/issues/362)) ([7bbb25b](https://github.com/pm7y/AzureEventGridSimulator/commit/7bbb25b3e75a658020ae4981a36440195cdf01c4))
* **actions:** bump the actions group with 5 updates ([#369](https://github.com/pm7y/AzureEventGridSimulator/issues/369)) ([f727d31](https://github.com/pm7y/AzureEventGridSimulator/commit/f727d318cd262ff0ffd66eb6419cd40ca9b64d4b))
* **nuget:** bump Aspire to 13.6.5 ([#346](https://github.com/pm7y/AzureEventGridSimulator/issues/346)) ([08d2d65](https://github.com/pm7y/AzureEventGridSimulator/commit/08d2d654e4eaace444984427b532d68fb9cfb535))
* **nuget:** Bump Aspire.Hosting.AppHost and 8 others ([#365](https://github.com/pm7y/AzureEventGridSimulator/issues/365)) ([df63a89](https://github.com/pm7y/AzureEventGridSimulator/commit/df63a890edd29b094d8ecccb6d13516ed2d60159))
* **nuget:** Bump Aspire.Hosting.AppHost from 13.6.5 to 17.0.0 ([#355](https://github.com/pm7y/AzureEventGridSimulator/issues/355)) ([a4e5b6a](https://github.com/pm7y/AzureEventGridSimulator/commit/a4e5b6aa88e4c05c5e10537bab26a9ff17f7c6a9))
* **nuget:** Bump coverlet.collector and 9 others ([#353](https://github.com/pm7y/AzureEventGridSimulator/issues/353)) ([1914c3f](https://github.com/pm7y/AzureEventGridSimulator/commit/1914c3f3bed38c2a0548061e4e24f4df00aa3b34))
* **nuget:** Bump MessagePack from 3.1.12 to 4.0.0 ([#366](https://github.com/pm7y/AzureEventGridSimulator/issues/366)) ([710d996](https://github.com/pm7y/AzureEventGridSimulator/commit/710d996d4ab31560c688cdd3030c940a0fa76636))
* **nuget:** Bump Microsoft.Extensions.ServiceDiscovery from 10.11.0 to 11.0.0 ([#351](https://github.com/pm7y/AzureEventGridSimulator/issues/351)) ([3ac46a4](https://github.com/pm7y/AzureEventGridSimulator/commit/3ac46a4dec43a0245a013f5174d03c56789e18c5))
* **nuget:** Bump Serilog.AspNetCore from 10.0.0 to 11.0.1 ([#371](https://github.com/pm7y/AzureEventGridSimulator/issues/371)) ([38a5480](https://github.com/pm7y/AzureEventGridSimulator/commit/38a5480bd009dd29501471b3d819cc3d44997bf0))
* **nuget:** Bump Serilog.Settings.Configuration from 10.0.1 to 11.0.0 ([#361](https://github.com/pm7y/AzureEventGridSimulator/issues/361)) ([ed851f5](https://github.com/pm7y/AzureEventGridSimulator/commit/ed851f50c2cc46b0b82ed8577e2520093f08a3f3))
* **nuget:** Bump Serilog.Sinks.File from 7.0.0 to 8.0.0 ([#368](https://github.com/pm7y/AzureEventGridSimulator/issues/368)) ([aa62510](https://github.com/pm7y/AzureEventGridSimulator/commit/aa625108a956d607d881b101f68e53410813c84a))
* **nuget:** Bump System.Security.Cryptography.Pkcs from 10.0.14 to 11.0.0 ([#352](https://github.com/pm7y/AzureEventGridSimulator/issues/352)) ([13670d2](https://github.com/pm7y/AzureEventGridSimulator/commit/13670d2a55fe325ab36342e4cb52b3e37ec18265))
* **nuget:** Bump System.Text.Json from 10.0.14 to 10.0.16 ([#373](https://github.com/pm7y/AzureEventGridSimulator/issues/373)) ([6888c2a](https://github.com/pm7y/AzureEventGridSimulator/commit/6888c2a2b16b59dc725e62babcb41a773de032fd))
* **nuget:** Bump the minor-and-patch group with 11 updates ([#350](https://github.com/pm7y/AzureEventGridSimulator/issues/350)) ([27efb59](https://github.com/pm7y/AzureEventGridSimulator/commit/27efb5964ee0892b4a6b18d7c3bbffc76b35e6e8))
* **nuget:** Bump the minor-and-patch group with 2 updates ([#380](https://github.com/pm7y/AzureEventGridSimulator/issues/380)) ([b723e34](https://github.com/pm7y/AzureEventGridSimulator/commit/b723e34ae7af9109ae879cd8584226eeceaadbc4))
* **nuget:** Bump the minor-and-patch group with 3 updates ([#376](https://github.com/pm7y/AzureEventGridSimulator/issues/376)) ([f3ecbf8](https://github.com/pm7y/AzureEventGridSimulator/commit/f3ecbf8275e40f256c3864ff543046ebfee00628))
* **nuget:** Bump the minor-and-patch group with 5 updates ([#363](https://github.com/pm7y/AzureEventGridSimulator/issues/363)) ([73b30e6](https://github.com/pm7y/AzureEventGridSimulator/commit/73b30e61aba5d695eb4d58a8e56847b9b0958a7a))

## [6.1.0](https://github.com/pm7y/AzureEventGridSimulator/compare/6.0.0...6.1.0) (2026-11-10)


### Features

* add Aspire hosting integration ([#342](https://github.com/pm7y/AzureEventGridSimulator/issues/342)) ([d2624df](https://github.com/pm7y/AzureEventGridSimulator/commit/d2624dfd12335ecd54d33871bc2eeef2e554efee)), closes [#312](https://github.com/pm7y/AzureEventGridSimulator/issues/312)


### Dependencies

* **actions:** bump danielpalme/ReportGenerator-GitHub-Action ([#339](https://github.com/pm7y/AzureEventGridSimulator/issues/339)) ([e07f6d0](https://github.com/pm7y/AzureEventGridSimulator/commit/e07f6d09dd6001754934222420258214fb2ebf4f))
* **actions:** bump the actions group with 3 updates ([#325](https://github.com/pm7y/AzureEventGridSimulator/issues/325)) ([66e60d3](https://github.com/pm7y/AzureEventGridSimulator/commit/66e60d36a66c248877398ea693b52b88b403c838))
* **actions:** bump the actions group with 3 updates ([#333](https://github.com/pm7y/AzureEventGridSimulator/issues/333)) ([1aae6f9](https://github.com/pm7y/AzureEventGridSimulator/commit/1aae6f9a34152f3834779abdafdd3af194747c2f))
* **actions:** bump the actions group with 4 updates ([#330](https://github.com/pm7y/AzureEventGridSimulator/issues/330)) ([5eac9cb](https://github.com/pm7y/AzureEventGridSimulator/commit/5eac9cb4908ebc1c017c308d3f5bdfa075044ff7))
* **actions:** bump the actions group with 4 updates ([#334](https://github.com/pm7y/AzureEventGridSimulator/issues/334)) ([478a6cf](https://github.com/pm7y/AzureEventGridSimulator/commit/478a6cfe4f479f585b4e2c378781896559aecbf0))
* **actions:** bump the actions group with 6 updates ([#340](https://github.com/pm7y/AzureEventGridSimulator/issues/340)) ([b68549f](https://github.com/pm7y/AzureEventGridSimulator/commit/b68549f42c9d0f4791fd14fa11043c28d247855c))
* **nuget:** Bump Aspire.Hosting.Azure.EventHubs and 11 others ([#337](https://github.com/pm7y/AzureEventGridSimulator/issues/337)) ([f7fab98](https://github.com/pm7y/AzureEventGridSimulator/commit/f7fab98d88620ce439ef6b9cc086d32b69ee8daa))
* **nuget:** Bump Aspire.Hosting.Azure.EventHubs and 12 others ([#326](https://github.com/pm7y/AzureEventGridSimulator/issues/326)) ([ed087f7](https://github.com/pm7y/AzureEventGridSimulator/commit/ed087f73589a579582ee77fe2628ce8e9da13c2f))
* **nuget:** Bump MessagePack from 2.5.303 to 3.1.12 ([#336](https://github.com/pm7y/AzureEventGridSimulator/issues/336)) ([d50b878](https://github.com/pm7y/AzureEventGridSimulator/commit/d50b87892e2819507ac6d134b86bc390df7dec21))
* **nuget:** Bump the minor-and-patch group with 1 update ([#338](https://github.com/pm7y/AzureEventGridSimulator/issues/338)) ([2ac4898](https://github.com/pm7y/AzureEventGridSimulator/commit/2ac489870e92df56fb59e92ff50a0bed4b486555))
* **nuget:** Bump the minor-and-patch group with 13 updates ([#335](https://github.com/pm7y/AzureEventGridSimulator/issues/335)) ([8b8effe](https://github.com/pm7y/AzureEventGridSimulator/commit/8b8effeb5427277a05364e97292b4fc687c7e48a))
* **nuget:** Bump the minor-and-patch group with 3 updates ([#341](https://github.com/pm7y/AzureEventGridSimulator/issues/341)) ([7ac43d6](https://github.com/pm7y/AzureEventGridSimulator/commit/7ac43d62fa11c33d5d009d9e3b58a31809dbe96d))
* **nuget:** Bump the minor-and-patch group with 6 updates ([#328](https://github.com/pm7y/AzureEventGridSimulator/issues/328)) ([584141e](https://github.com/pm7y/AzureEventGridSimulator/commit/584141e5d2a4fd8dadba72c02ac6cc82ae1dade2))
* **nuget:** Bump the minor-and-patch group with 7 updates ([#329](https://github.com/pm7y/AzureEventGridSimulator/issues/329)) ([fb60606](https://github.com/pm7y/AzureEventGridSimulator/commit/fb60606aefb98bddfd4e24e9857db9a8f45ab258))
* **nuget:** Bump the minor-and-patch group with 9 updates ([#332](https://github.com/pm7y/AzureEventGridSimulator/issues/332)) ([6368a93](https://github.com/pm7y/AzureEventGridSimulator/commit/6368a93199c866ab3d2fee30df36537de8782c21))

## [6.0.0](https://github.com/pm7y/AzureEventGridSimulator/compare/5.1.0...6.0.0) (2026-09-19)


### ⚠ BREAKING CHANGES

* the Docker image now runs as the non-root 'app' user (UID 1654). Mounted certificates and config files must be readable by that user, and mounted dead-letter or log folders writable by it (see the wiki's Docker page).
* the published global tool now requires the .NET 10 runtime. Users on the .NET 8 or 9 runtimes can no longer install or run azure-eventgrid-simulator and must upgrade to the .NET 10 runtime.
* subscriptions with more than 25 filter values across all advanced filters now fail startup validation, and missing-key events no longer match StringNotContains/StringNotBeginsWith/StringNotEndsWith filters.

### Features

* drop .NET 8/9 support, target .NET 10 only, and upgrade packages ([#298](https://github.com/pm7y/AzureEventGridSimulator/issues/298)) ([8e7dc3c](https://github.com/pm7y/AzureEventGridSimulator/commit/8e7dc3cd3a38200a690b557d95bc4b42488d462a))


### Bug Fixes

* deep-dive review fixes for filtering semantics, schema fidelity, reliability and build isolation ([#287](https://github.com/pm7y/AzureEventGridSimulator/issues/287)) ([0be4a46](https://github.com/pm7y/AzureEventGridSimulator/commit/0be4a4678b2e79460b29a98eb2adec833ea439ce))
* resolve seven bugs found in the repo review ([#321](https://github.com/pm7y/AzureEventGridSimulator/issues/321)) ([cb075ea](https://github.com/pm7y/AzureEventGridSimulator/commit/cb075ead184105c1a4bb5f52fc095019a6abee2e))
* resolve the remaining repo review items ([#322](https://github.com/pm7y/AzureEventGridSimulator/issues/322)) ([05f2047](https://github.com/pm7y/AzureEventGridSimulator/commit/05f2047a3532dc0ee06f2b06ccd334081f9c7762))


### Dependencies

* **actions:** bump actions/checkout from 6 to 7 in the actions group ([#300](https://github.com/pm7y/AzureEventGridSimulator/issues/300)) ([53fb201](https://github.com/pm7y/AzureEventGridSimulator/commit/53fb20158a8577da506273b5eee4d3e648384ac7))
* **actions:** bump actions/setup-dotnet in the actions group ([#307](https://github.com/pm7y/AzureEventGridSimulator/issues/307)) ([bbe819d](https://github.com/pm7y/AzureEventGridSimulator/commit/bbe819d57dfd03d23a601cf4ef89bcef2f468762))
* **actions:** bump hadolint/hadolint-action ([#311](https://github.com/pm7y/AzureEventGridSimulator/issues/311)) ([5dbc98d](https://github.com/pm7y/AzureEventGridSimulator/commit/5dbc98d2ee0542249ecd217e8dcef19e1122fd9f))
* **actions:** bump hadolint/hadolint-action in the actions group ([#317](https://github.com/pm7y/AzureEventGridSimulator/issues/317)) ([67f0436](https://github.com/pm7y/AzureEventGridSimulator/commit/67f0436c9c96df035962f935ae380b0954b933ca))
* **nuget:** Bump Azure.Storage.Queues and 3 others ([#299](https://github.com/pm7y/AzureEventGridSimulator/issues/299)) ([65216be](https://github.com/pm7y/AzureEventGridSimulator/commit/65216beda344511a8ea4128bdd3b9af2aa684a18))
* **nuget:** Bump JetBrains.Annotations from 2025.2.4 to 2026.2.0 ([#302](https://github.com/pm7y/AzureEventGridSimulator/issues/302)) ([0991ac2](https://github.com/pm7y/AzureEventGridSimulator/commit/0991ac2e4035be62cd232da38fbedcc08f219236))
* **nuget:** Bump NSubstitute from 5.3.0 to 6.0.0 ([#306](https://github.com/pm7y/AzureEventGridSimulator/issues/306)) ([6b65558](https://github.com/pm7y/AzureEventGridSimulator/commit/6b655587ea495f96835a9a066f4c6fef1fec6cc2))
* **nuget:** Bump the minor-and-patch group with 1 update ([#304](https://github.com/pm7y/AzureEventGridSimulator/issues/304)) ([3f5b971](https://github.com/pm7y/AzureEventGridSimulator/commit/3f5b971a33be84fb32f89b867fc8305c486075e5))
* **nuget:** Bump the minor-and-patch group with 1 update ([#309](https://github.com/pm7y/AzureEventGridSimulator/issues/309)) ([7c2d494](https://github.com/pm7y/AzureEventGridSimulator/commit/7c2d494688260eead438a48b3048c856f2b06ee0))
* **nuget:** Bump the minor-and-patch group with 1 update ([#319](https://github.com/pm7y/AzureEventGridSimulator/issues/319)) ([ad06047](https://github.com/pm7y/AzureEventGridSimulator/commit/ad06047a35bee59a700c483dd1acb414979f0d9c))
* **nuget:** Bump the minor-and-patch group with 10 updates ([#308](https://github.com/pm7y/AzureEventGridSimulator/issues/308)) ([fe4d44f](https://github.com/pm7y/AzureEventGridSimulator/commit/fe4d44f8ec72bf0faf3dda7d6448ad49d702a025))
* **nuget:** Bump the minor-and-patch group with 10 updates ([#316](https://github.com/pm7y/AzureEventGridSimulator/issues/316)) ([51a6d1f](https://github.com/pm7y/AzureEventGridSimulator/commit/51a6d1fd346904040612e76f4bc17aa8ae375106))
* **nuget:** Bump the minor-and-patch group with 2 updates ([#310](https://github.com/pm7y/AzureEventGridSimulator/issues/310)) ([7b89ecd](https://github.com/pm7y/AzureEventGridSimulator/commit/7b89ecd0da01617c3467b04dc8eb2a23ccfe41bf))
* **nuget:** Bump the minor-and-patch group with 3 updates ([#313](https://github.com/pm7y/AzureEventGridSimulator/issues/313)) ([a50a87f](https://github.com/pm7y/AzureEventGridSimulator/commit/a50a87ff8381e017f24b4829fda70f997f043ac0))
* **nuget:** Bump the minor-and-patch group with 4 updates ([#305](https://github.com/pm7y/AzureEventGridSimulator/issues/305)) ([cba348b](https://github.com/pm7y/AzureEventGridSimulator/commit/cba348b9eb76e3beb024b5fb87642e97bb483c1d))
* **nuget:** Bump the minor-and-patch group with 5 updates ([#318](https://github.com/pm7y/AzureEventGridSimulator/issues/318)) ([d49ba05](https://github.com/pm7y/AzureEventGridSimulator/commit/d49ba05639156aeeaa238bd0024fc8b3706c0a74))
* **nuget:** Bump the minor-and-patch group with 5 updates ([#320](https://github.com/pm7y/AzureEventGridSimulator/issues/320)) ([544f783](https://github.com/pm7y/AzureEventGridSimulator/commit/544f783587270e9b342a2f6d01982c5adf4a2492))
* **nuget:** Bump the minor-and-patch group with 6 updates ([#314](https://github.com/pm7y/AzureEventGridSimulator/issues/314)) ([52cb85c](https://github.com/pm7y/AzureEventGridSimulator/commit/52cb85c60e35e812d921ef5ce430b148e6308808))
* **nuget:** Bump the minor-and-patch group with 9 updates ([#303](https://github.com/pm7y/AzureEventGridSimulator/issues/303)) ([cb7bef6](https://github.com/pm7y/AzureEventGridSimulator/commit/cb7bef6ca40127fb29dfe73f933cc0cf5601f0c6))
* **nuget:** Bump xunit.runner.visualstudio from 3.1.5 to 4.0.0 ([#315](https://github.com/pm7y/AzureEventGridSimulator/issues/315)) ([c511509](https://github.com/pm7y/AzureEventGridSimulator/commit/c511509df277686fdb510c2a04af03f3adeec801))

## [5.1.0](https://github.com/pm7y/AzureEventGridSimulator/compare/5.0.0...5.1.0) (2026-06-05)


### Features

* **cloudevents:** preserve extension attributes through ingestion and delivery ([#286](https://github.com/pm7y/AzureEventGridSimulator/issues/286)) ([f98124e](https://github.com/pm7y/AzureEventGridSimulator/commit/f98124e35ee19491b996158193aee10889a38102))


### Dependencies

* **actions:** bump googleapis/release-please-action ([#279](https://github.com/pm7y/AzureEventGridSimulator/issues/279)) ([9215283](https://github.com/pm7y/AzureEventGridSimulator/commit/92152836584ed09c72ec0e332362afd351bf5de7))
* **actions:** bump the actions group across 1 directory with 6 updates ([#267](https://github.com/pm7y/AzureEventGridSimulator/issues/267)) ([bf83089](https://github.com/pm7y/AzureEventGridSimulator/commit/bf8308967c9f4464f219927f7ef0fcaa35d47ac2))
* **actions:** bump the actions group with 2 updates ([#275](https://github.com/pm7y/AzureEventGridSimulator/issues/275)) ([88b986a](https://github.com/pm7y/AzureEventGridSimulator/commit/88b986a9860d45436d2cc104d74fb1a9e050f15e))
* **nuget:** Bump coverlet.collector from 8.0.1 to 10.0.0 ([#278](https://github.com/pm7y/AzureEventGridSimulator/issues/278)) ([2017c51](https://github.com/pm7y/AzureEventGridSimulator/commit/2017c5101dc6498daf402e50a3df4749a37de1a4))
* **nuget:** Bump the minor-and-patch group with 12 updates ([#280](https://github.com/pm7y/AzureEventGridSimulator/issues/280)) ([56e522b](https://github.com/pm7y/AzureEventGridSimulator/commit/56e522bdacd8db8aefa82b2e68918a28228d0b21))
* **nuget:** Bump the minor-and-patch group with 13 updates ([#284](https://github.com/pm7y/AzureEventGridSimulator/issues/284)) ([a68a10e](https://github.com/pm7y/AzureEventGridSimulator/commit/a68a10e75643ba2ff04d3225772e9219c5d8cf6d))
* **nuget:** Bump the minor-and-patch group with 4 updates ([#277](https://github.com/pm7y/AzureEventGridSimulator/issues/277)) ([063b12d](https://github.com/pm7y/AzureEventGridSimulator/commit/063b12dc0d6ffce0f35adc0a9966b92a506ee6de))
* **nuget:** Bump the minor-and-patch group with 5 updates ([#270](https://github.com/pm7y/AzureEventGridSimulator/issues/270)) ([38bd900](https://github.com/pm7y/AzureEventGridSimulator/commit/38bd900f7afd33e901e0a2807413f9ead5d792e4))
* **nuget:** Bump the minor-and-patch group with 6 updates ([#274](https://github.com/pm7y/AzureEventGridSimulator/issues/274)) ([7beb463](https://github.com/pm7y/AzureEventGridSimulator/commit/7beb463fa5db2cebbc2934ad0eecd6781057a61b))
* **nuget:** Bump the minor-and-patch group with 7 updates ([#268](https://github.com/pm7y/AzureEventGridSimulator/issues/268)) ([68bcaa3](https://github.com/pm7y/AzureEventGridSimulator/commit/68bcaa3ebc1b9f4aac064fa739ea73a35f7e7bcc))
* **nuget:** Bump the minor-and-patch group with 7 updates ([#271](https://github.com/pm7y/AzureEventGridSimulator/issues/271)) ([d75b124](https://github.com/pm7y/AzureEventGridSimulator/commit/d75b1240b0e6d6060a30986c949073998d1c95f0))
* **nuget:** Bump the minor-and-patch group with 8 updates ([#272](https://github.com/pm7y/AzureEventGridSimulator/issues/272)) ([3b08f88](https://github.com/pm7y/AzureEventGridSimulator/commit/3b08f881cab79577e55838f15ad7e0cf8b187ba3))
* **nuget:** Bump the minor-and-patch group with 9 updates ([#276](https://github.com/pm7y/AzureEventGridSimulator/issues/276)) ([b78addb](https://github.com/pm7y/AzureEventGridSimulator/commit/b78addb29f7e2482bb6b248609d4389d3dfe89b1))

## [5.0.0](https://github.com/pm7y/AzureEventGridSimulator/compare/4.6.3...5.0.0) (2026-02-18)


### ⚠ BREAKING CHANGES

* Service Bus message bodies are now single JSON objects instead of single-element arrays. Consumers that parse the array format will need to be updated.

### Bug Fixes

* integrate DOMPurify to sanitize innerHTML assignments in dashboard ([#252](https://github.com/pm7y/AzureEventGridSimulator/issues/252)) ([46bfac5](https://github.com/pm7y/AzureEventGridSimulator/commit/46bfac57a03057b749232bd0ba374de5e338e265))
* Send Service Bus events as single objects instead of arrays ([#261](https://github.com/pm7y/AzureEventGridSimulator/issues/261)) ([d033b19](https://github.com/pm7y/AzureEventGridSimulator/commit/d033b198b229418ca0a6b565221d242545d32576))


### Dependencies

* **nuget:** Bump the minor-and-patch group with 2 updates ([#253](https://github.com/pm7y/AzureEventGridSimulator/issues/253)) ([786b8e5](https://github.com/pm7y/AzureEventGridSimulator/commit/786b8e56f4673b93c8ed9ed0f868c566e7376347))
* **nuget:** Bump the minor-and-patch group with 2 updates ([#254](https://github.com/pm7y/AzureEventGridSimulator/issues/254)) ([c90650a](https://github.com/pm7y/AzureEventGridSimulator/commit/c90650a21b3467e2390f420d0148564a2d7aadd7))
* **nuget:** Bump the minor-and-patch group with 2 updates ([#260](https://github.com/pm7y/AzureEventGridSimulator/issues/260)) ([9497ecf](https://github.com/pm7y/AzureEventGridSimulator/commit/9497ecf56e3c16533287389496bdb9177854db38))
* **nuget:** Bump the minor-and-patch group with 3 updates ([#249](https://github.com/pm7y/AzureEventGridSimulator/issues/249)) ([a43306c](https://github.com/pm7y/AzureEventGridSimulator/commit/a43306cbf949be95f1009389c36ed2acbc4c8e70))
* **nuget:** Bump the minor-and-patch group with 4 updates ([#256](https://github.com/pm7y/AzureEventGridSimulator/issues/256)) ([ebfb116](https://github.com/pm7y/AzureEventGridSimulator/commit/ebfb116d8e790f43b484a649ca9bb62f9a145e47))
* **nuget:** Bump the minor-and-patch group with 6 updates ([#257](https://github.com/pm7y/AzureEventGridSimulator/issues/257)) ([1fc6069](https://github.com/pm7y/AzureEventGridSimulator/commit/1fc6069e201cb77ef7f3a98b7c2e6ebe0b4e9d70))
* **nuget:** Bump the minor-and-patch group with 9 updates ([#262](https://github.com/pm7y/AzureEventGridSimulator/issues/262)) ([bae6b1b](https://github.com/pm7y/AzureEventGridSimulator/commit/bae6b1b8781e6e0d0e90436fa46b386e7e2f1ebf))

## [4.6.3](https://github.com/pm7y/AzureEventGridSimulator/compare/4.6.2...4.6.3) (2025-12-26)


### Bug Fixes

* release ([#247](https://github.com/pm7y/AzureEventGridSimulator/issues/247)) ([84b41dd](https://github.com/pm7y/AzureEventGridSimulator/commit/84b41dd61e2d5a5ee4ebb15c3aa0e27c5f884f39))

## [4.6.2](https://github.com/pm7y/AzureEventGridSimulator/compare/4.6.1...4.6.2) (2025-12-26)


### Bug Fixes

* fix-release ([#245](https://github.com/pm7y/AzureEventGridSimulator/issues/245)) ([c15dc81](https://github.com/pm7y/AzureEventGridSimulator/commit/c15dc8163bd0684e2a503066de7e3dc327fa0481))

## [4.6.1](https://github.com/pm7y/AzureEventGridSimulator/compare/4.6.0...4.6.1) (2025-12-26)


### Bug Fixes

* Build Race Condition ([#244](https://github.com/pm7y/AzureEventGridSimulator/issues/244)) ([e07be4d](https://github.com/pm7y/AzureEventGridSimulator/commit/e07be4d9398ebfacbc1bb319442424a75ead4a6d))
* Fix Code Scanning Alerts ([#241](https://github.com/pm7y/AzureEventGridSimulator/issues/241)) ([f1d1463](https://github.com/pm7y/AzureEventGridSimulator/commit/f1d14630b377e115ddfe05242394d02bcae914cf))
* Release ([#243](https://github.com/pm7y/AzureEventGridSimulator/issues/243)) ([98e69a8](https://github.com/pm7y/AzureEventGridSimulator/commit/98e69a8f0d0918c2fce373cd5dbb3e7396abaeab))

## [4.6.0](https://github.com/pm7y/AzureEventGridSimulator/compare/4.5.0...4.6.0) (2025-12-26)


### Features

* Code formatting cleanup and Postman test reorganization ([#240](https://github.com/pm7y/AzureEventGridSimulator/issues/240)) ([79eca3d](https://github.com/pm7y/AzureEventGridSimulator/commit/79eca3dd4e28ccdd9b97c9d1cca81601490044f8))
* Enable null reference types ([#239](https://github.com/pm7y/AzureEventGridSimulator/issues/239)) ([08ab11e](https://github.com/pm7y/AzureEventGridSimulator/commit/08ab11e7d71e5ae3eadd47a4d4cd39dea147f4bb))


### Bug Fixes

* Remove DateTime in favour of TimeProvder and DateTimeOffset ([#238](https://github.com/pm7y/AzureEventGridSimulator/issues/238)) ([16ee484](https://github.com/pm7y/AzureEventGridSimulator/commit/16ee484ea5b4bc8025cbcd94d9256e63100211cf))


### Dependencies

* **actions:** bump the actions group with 5 updates ([#233](https://github.com/pm7y/AzureEventGridSimulator/issues/233)) ([346cfbb](https://github.com/pm7y/AzureEventGridSimulator/commit/346cfbbcaed7e1fbf7ab6abb748e8bae4dd496ff))

## [4.5.0](https://github.com/pm7y/AzureEventGridSimulator/compare/4.4.0...4.5.0) (2025-12-22)


### Features

* Dashboard MVP ([#231](https://github.com/pm7y/AzureEventGridSimulator/issues/231)) ([4559a3c](https://github.com/pm7y/AzureEventGridSimulator/commit/4559a3c5c40894c1eced0b2566b8526671d59420))

## [4.4.0](https://github.com/pm7y/AzureEventGridSimulator/compare/4.3.0...4.4.0) (2025-12-21)


### Features

* Add Event Hub Subscriber support ([#227](https://github.com/pm7y/AzureEventGridSimulator/issues/227)) ([c164b62](https://github.com/pm7y/AzureEventGridSimulator/commit/c164b620c87aba090b6a4566a2115c068221b006))


### Bug Fixes

* Code scanning alerts ([#228](https://github.com/pm7y/AzureEventGridSimulator/issues/228)) ([07bc08b](https://github.com/pm7y/AzureEventGridSimulator/commit/07bc08b6e2a0592c98d0a49de5b713d08344a40d))
* Docker.md path fix ([#223](https://github.com/pm7y/AzureEventGridSimulator/issues/223)) ([d732346](https://github.com/pm7y/AzureEventGridSimulator/commit/d732346179da606ac976ec9f37b331b664001bd8))

## [4.3.0](https://github.com/pm7y/AzureEventGridSimulator/compare/4.2.2...4.3.0) (2025-12-17)


### Features

* Add retry & dead letter support ([#220](https://github.com/pm7y/AzureEventGridSimulator/issues/220)) ([bff1bf1](https://github.com/pm7y/AzureEventGridSimulator/commit/bff1bf1fb32941840645061111736b9a56aa4d68))

## [4.2.2](https://github.com/pm7y/AzureEventGridSimulator/compare/4.2.1...4.2.2) (2025-12-17)


### Bug Fixes

* specify framework for publish in release workflow ([#217](https://github.com/pm7y/AzureEventGridSimulator/issues/217)) ([f7d4803](https://github.com/pm7y/AzureEventGridSimulator/commit/f7d48036111ba707de43b4348e32ccc06fb10b02))

## [4.2.1](https://github.com/pm7y/AzureEventGridSimulator/compare/4.2.0...4.2.1) (2025-12-17)


### Bug Fixes

* Trigger docker/nuget actions when release is published ([#215](https://github.com/pm7y/AzureEventGridSimulator/issues/215)) ([3e496ff](https://github.com/pm7y/AzureEventGridSimulator/commit/3e496ff1f6e1953351b91efca1f78db011d2d4b2))

## [4.2.0](https://github.com/pm7y/AzureEventGridSimulator/compare/4.1.2...4.2.0) (2025-12-17)


### Features

* Support for running as a 'dotnet tool' ([e12f849](https://github.com/pm7y/AzureEventGridSimulator/commit/e12f849c2a543165a86aaebe96a408d52199ca06))


### Dependencies

* **actions:** bump the actions group with 3 updates ([#205](https://github.com/pm7y/AzureEventGridSimulator/issues/205)) ([6ead0bc](https://github.com/pm7y/AzureEventGridSimulator/commit/6ead0bce10defc4c3b6f392adaed541924efe88f))
* **nuget:** Bump the minor-and-patch group with 8 updates ([#206](https://github.com/pm7y/AzureEventGridSimulator/issues/206)) ([5aecd6d](https://github.com/pm7y/AzureEventGridSimulator/commit/5aecd6d74b7094926fcfa7725f9da86ac301ed24))
