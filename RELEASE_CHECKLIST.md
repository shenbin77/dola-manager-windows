# DOLA Manager v2.3.11 鍙戝竷妫€鏌ヨ〃

## 鑷姩鍖栦笌闈欐€侀棬妲?
- [x] Release 鏋勫缓鍙?win-x64 鑷寘鍚彂甯冨畬鎴?- [x] 610 閫氳繃 / 0 澶辫触 / 0 璺宠繃
- [x] FileVersion 涓?`2.3.11.0`
- [x] 姝ｅ紡鍖呭叡 7 涓《灞傞」锛涙棫 exe/dll 澶囦唤宸茬Щ鍑烘寮忕洰褰曪紝褰掓。鍒?`release\archive`
- [x] 姝ｅ紡鍖?WebView2銆丆ookies銆丩ogin Data銆丠istory 娉勬紡鏁颁负 0
- [x] SHA256 涓?`5A14646884E5CDB55F4E0429BEF9D14239DDC9251A3DC3962B23673F17671873`
- [x] `release/current.json` 鎸囧悜 `DOLA_Manager_v2.3.11_final_20260716`
- [x] 鏈€澶ц棰戝苟鍙戠‖闄愬埗涓?12锛屽崟璐﹀彿绉熺害浠嶄负涓茶

## v2.3.11 鍥炲綊闂幆

- [x] fresh/cached 鐧诲綍鐘舵€佹媶鍒嗭紝fresh 璇佹嵁浣跨敤鐙珛 `LastLoginVerifiedAt`
- [x] 杩囨湡 freshness 涓嶅啀琚伐鍘傝褰撴垚鐧诲嚭鎴栭搴︿负 0锛涚紦瀛樹細璇濊繘鍏ュ€欓€夊悗鍏堝仛瀹炴椂棰勬
- [x] 鈥滀粖鏃ユ鏁板凡杈句笂闄愨€濈瓑瀹為檯鏂囨浼樺厛褰掔被涓洪搴﹁€楀敖锛屼笉杩涘叆 awaiting
- [x] awaiting 鏃т换鍔′細閲嶆柊妫€鏌ラ搴﹂〉锛屽苟閲婃斁璐﹀彿绉熺害銆乬eneration/read-only capture 缁戝畾
- [x] CDP 闄嶇骇鍚庨噸鏂板垎绫婚搴﹂敊璇紱涓存椂绉熺害鍗犵敤鍙瓑寰咃紝涓嶈鍒ゅ叏閮ㄨ处鍙疯€楀敖
- [x] Retrying 涓嶅啀閿欒瑙﹀彂 TaskCompleted(false) / completed 闃熷垪浜嬩欢
- [x] 鍚姩鏈熸棤浜轰粙鍏ュ鏍告帴绾匡細鍏堟鏌ュ凡鏈変細璇濓紝纭澶辨晥鍚庢墠鑷姩鐧诲綍
- [x] 闅愯棌鐧诲綍 DOM 涓嶄綔涓洪€€鍑鸿瘉鎹紱鍙鐧诲綍 UI 鎵嶈兘瑙﹀彂鏄庣‘鏈櫥褰曞垽鏂?- [x] 瑕嗙洊榛戣壊 Google 澶ф寜閽€佸渾褰?Google 鍥炬爣銆丩INE 骞跺瓨涓夌被 DOLA 鐧诲綍 UI
- [x] DOLA blob 杩涘叆缁熶竴鍘绘按鍗版祦绋嬶紝骞朵笖涓嶅洜 URL query 澹扮О鏃犳按鍗拌€岃烦杩囧鐞?- [x] `img src=blob:` 灏侀潰/缂╃暐鍥句笉浼氬啀琚綋鎴愯棰?blob锛宐lob fetch 寰楀埌 `image/*` 浼氭嫆缁濆苟鍥為€€鐪熷疄 video 鎹曡幏
- [x] DOLA 鏂扮増姣斾緥鍏ュ彛闅愯棌鍦?`鏇村` / `More` / `璁剧疆` 鏃跺彲浠ユ墦寮€婧㈠嚭鑿滃崟閫夋嫨 `16:9`
- [x] DOLA 搴曢儴宸ュ叿鏍忔í鍚戣鍒囨瘮渚嬫寜閽椂锛屼細鍏堟粴鍔ㄥ伐鍏锋爮鍐嶉噸鏂版煡鎵?`16:9`
- [x] 鍗曚换鍔?retry 浼氬敜閱掕皟搴﹀櫒锛岄伩鍏?`Pending` 鍗′綇涓嶆墽琛?- [x] 宸ュ巶閲嶆柊鎻愪氦宸?Failed 鐨勫悓涓€ `attemptIdentity` 浼氱敤鏂?payload 鎭㈠骞堕噸鏂板叆闃燂紝涓嶅啀鍗″湪鏃уけ璐ヨ褰?- [x] API 鐘舵€佽鍙栧墠浼氫慨澶嶉潪缁堟€?completedAt 鑴忔暟鎹紝閬垮厤 `Pending + completedAt + 绌?mediaUrl` 璇宸ュ巶
- [x] 鍚姩鏃跺綊妗ｆ棫 `Pending/Retrying/Running` outbox 娈嬬暀锛岄伩鍏嶅伐鍘傛壂鐩樿鍒?API 闃熷垪澶栫殑绌哄獟浣撲换鍔?- [x] 濯掍綋绱㈠紩鎸佷箙鍖栵紝鏀寔閲嶅惎鎭㈠鍜屾棫绱犳潗绱㈠紩閲嶅缓
- [x] 閲嶅 `taskId` 鎷掔粷锛岀湡瀹炲皾璇曚互鐙珛 `attemptIdentity` 闅旂
- [x] 鏃ュ織 URL 鑴辨晱锛屼笉钀界洏鏁忔劅 query/token
- [x] 鍘嗗彶鎭㈠淇濇寔鍙锛屼笉鍥?awaiting 鑷姩閲嶆彁鐢熸垚浠诲姟

## 鐪熷疄杩愯闂ㄦ

- [x] v2.3.11 姝ｅ紡杩涚▼宸插惎鍔?- [x] API 杩斿洖 v2.3.11锛?0 loginReady銆?5 quotaSchedulable銆?5 quotaBlocked锛沠resh 婊氬姩鍊间笉鍐嶇缉鍑忓伐鍘傚閲?- [x] stale quota zero 娓呯悊宸插疄鏈烘墽琛岋細dry-run 鍛戒腑 22 涓棫 ledger 0锛宎pply 娓呯悊 22 涓紝澶嶆煡鍊欓€?0 涓紱褰撳墠淇濈暀 15 涓綋澶╃‘璁ょ殑棰濆害鑰楀敖璐﹀彿
- [x] stale quota zero 娓呯悊宸插姞 2 灏忔椂淇濇姢绐楀彛锛岀幇鍦烘柊椴?`quota_exhausted` 涓嶄細琚娓?- [x] 璇叆 awaiting 鐨勯搴︿换鍔″凡閫€鍑猴紱鏈€缁?`Pending=0`銆乣AwaitingReconciliation=0`銆乣Running=0`
- [x] 閲嶅惎鍚庡獟浣撶储寮曟仮澶嶅苟缁х画澧為暱锛屾渶缁堥獙鏀朵负 54 鏉?- [ ] 鏈疆鐪熷疄杩愯缁撴潫鍚庣‘璁ゅ苟鍙?12 涓嬫病鏈夎处鍙风绾﹀啿绐併€侀噸澶嶆彁浜ゆ垨璇佹嵁涓茬嚎

## 鍙戝竷涓庡洖婊?
- [x] 姝ｅ紡鐩綍宸插噯澶囷細`D:\璞嗗寘DOLA澶氬紑绠＄悊鍣╘release\DOLA_Manager_v2.3.11_final_20260716`
- [x] v2.3.10 淇濈暀涓哄敮涓€鍥炴粴鐗堟湰
- [x] `%LOCALAPPDATA%\DaFangYue\WebView2\Accounts` 鏈竻鐞嗐€佹湭杩佺Щ銆佹湭瑕嗙洊
- [x] 鏈洜鏂扮増鍙戝竷鍒犻櫎鍘嗗彶 Profile銆佽处鍙峰瘑閽ャ€佷换鍔″洖鎵ф垨濯掍綋璇佹嵁

## 鏈夋剰淇濈暀鐨勮竟鐣?
- CAPTCHA銆佷袱姝ラ獙璇併€佺粍缁囩瓥鐣ュ拰鏈嶅姟绔富鍔ㄦ挙閿€浼氳瘽涓嶈兘鐢辨湰鍦颁唬鐮佹案涔呯粫杩囥€?- fresh 璇佹嵁浼氳繃鏈燂紱缂撳瓨浼氳瘽蹇呴』鍏堝鏍革紝涓嶈兘閫氳繃淇敼鍓嶇棰滆壊浼鎴愬湪绾裤€?- 骞冲彴濯掍綋 URL銆乥lob/HLS 琛屼负鍙婇〉闈?DOM 灏嗘潵浠嶅彲鑳藉彉鍖栵紝闇€瑕佷互鐪熷疄杩愯璇佹嵁鎸佺画鐩戞祴銆?- 鍘嗗彶 awaiting 蹇呴』鎸夎瘉鎹璐︼紝涓嶅厑璁镐负浜嗘竻闆剁姸鎬佽€岄噸澶嶆彁浜ゆ垨浼€犲畬鎴愩€?
