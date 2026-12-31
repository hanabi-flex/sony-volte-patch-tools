<#
이전 도구(sony-volte v0.1)의 설치 배치 파일이 PC에 설치한 것을 찾아 제거한다.
드라이버와 ADB는 이름이 아니라 내용(SHA-256)이 이전 도구의 파일과 같은 것만 지운다.
-List      찾은 것만 보이고 아무것도 바꾸지 않는다(관리자 권한이 필요 없다).
-LoadOnly  함수만 읽는다(시험용).
#>
param([switch]$List, [switch]$LoadOnly)

Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'

$AdbFolder = 'C:\adb'
$InfFolder = Join-Path $env:windir 'INF'
$EnvironmentKey = 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment'
$DeviceKey = 'HKLM:\SYSTEM\CurrentControlSet\Enum'
$ClassKey = 'HKLM:\SYSTEM\CurrentControlSet\Control\Class'
$UninstallKeys = @(
    'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall'
    'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall'
)

# 이전 도구의 Driver 폴더에 있는 INF.
$LegacyInf = @{
    '775ad68ab3674ffca0839d1cfc40b720cb22dc0c4782805e525b64b70aa4fff4' = 'adb_dev_driver.inf'
    'e293a4d4b7e3ae6636d2e24c3ca50e28b78d3f8d05ace978cbaab4351330c11d' = 'adb_driver_dev.inf'
    '8681e08a81d7cc5dd595e75126ec2c9365c3cebc2b25c43463da2b7140953d08' = 'android_winusb.inf'
    '0f85e0af05bb2d677cb3a1a9690e40849972c745bcf2b458d8e0b86a13a30414' = 'ansmw60e.inf'
    'bb1e8e64ba611e90be4bee7f7a52fcbd236cfa22c19b166405e9e1c86850839d' = 'applekis.inf'
    '9ee56e8f060a6fa4a5cfe485ebcfc8d61eb1be6f5ee6445a759dea66681b47d2' = 'asmthub3.inf'
    'c84ae4caf28146628f86b64f8e0e6b6911dc960e2e75dd15d787257d28474812' = 'asmtxhci.inf'
    'aa31628de97f9456082705d9ab9447b22b988f1e5091a8033fa19e51c9c6623f' = 'c7xxphone.inf'
    '294c2f69495ebd90e92d985a8fac4f4a7ae9b7ebaed97f6a3141d58bc735f1eb' = 'ccdcmbsamx64.inf'
    '2ff9a5534ff46a28198e045285e56656a9cdf8e50b4a72c69181071634380e3a' = 'cdc-acm.inf'
    '66f9d442a0044a31fdeb5cc28f18b44b34573fc681059c478afc38a14d699dd5' = 'cdc-acm.inf'
    '8ccaee1496ec84b9c6bf51f6c39b2ec5fd72779039a034c1ce73ccf46ecd7b5d' = 'cdc-acm.inf'
    '55f445225132b46db51b9faeda0fc7045c788bff726d713b436d57ca02e42901' = 'emergencydownload.inf'
    'd6b82899745922b9f92e6ccc16ba374c195c5f8e641d389ec833b22b76fcc11f' = 'ew_usbccgpfilter.inf'
    '4c9e1cb39d90b947d843f6bee3825fefec36b9a62c66a3f685a02ddb89c54015' = 'flashusb.inf'
    'ff361cdd7c814db0bea98578a731ef5c03bf457e06bca9950fdbab57a4d3c7f6' = 'ftdibus.inf'
    '00627112cf622cc6fb99a6b5de24fcc61b6d0a211a6bd1e90b985bcf9950f6d9' = 'ftdiport.inf'
    '93f291bcb48855bcf32d4e7b40bff7584067b5aa522350e38a644b7cf3a045c3' = 'ftdiport.inf'
    '475e27dd25d9ba574f697896feab928b0e32ce5234f4ebafb93b96e92b610876' = 'ggsomc.inf'
    '76ac468b3ac8052f8c4dc6485795d04cca8c6ec3e77f77688a85aa1fd64764ae' = 'ghsdiag.inf'
    '5be580b9bae1afaf432f02508538b47069cff9956a09708275fe54f4b003d7c4' = 'ghsnmea.inf'
    'bb20a951fb3a13c51f8e7bc24ae1b1a0dc661b43ce048bdcdac2703bfd70f83a' = 'hpreststub.inf'
    '8bec157887c6a9dcd943540a64873199a4266f591b92d0b15d0a203e703ba290' = 'hspusb.inf'
    '97f28648360d0ef083c800204602a4cf4a7c41959917624c063e30b97f7378ba' = 'hw_cdcacm.inf'
    'e2ab4ab72bfddab9e249d9e1a46ff151d9aa6951f78b73e888ca5c4bc8fc937f' = 'hw_cdcmdm.inf'
    '4459c1a5ac19062ba2415bd975bbed4d6641adafd5cd5c03d551d23f5f636bba' = 'hw_goadb.inf'
    '22c5d0f10a73aacab01c6497407db32e21891068c701eaf64e3895bb78aa862e' = 'hw_gohdb.inf'
    'eebbc180f5e3a9b0000a7e09dcfd48796484331ceb28910b7ef814d1da83e544' = 'hw_qumdm.inf'
    'd046fcc39b702314e31a41751f49246cd5c20f936d64c2a5aeef490bc8f8ce18' = 'hw_quser.inf'
    '1dd16ee9a82a2d068281cc468d5fc4dbb05d2d27940392358f346d616ccbbe67' = 'hw_quusbnet.inf'
    '17c0c070e74c4935e92d54fdb6a5c198de5eede8a942d3b1179c3c2f3f0460c1' = 'hw_usbdev.inf'
    '6f3ab94dc6f594be1e36196f8dfb674763af9b2b69e2462e962271e358cf0dfd' = 'lgandbus64.inf'
    'b531f756d468066ca9cf2a4da2fe85c2e937f96993ac426e1b14a577220ca5d2' = 'lganddiag64.inf'
    '311502cea9d0b9fee22dcf19188fa76058f5a9a4c0fc5ed53a7e86005b153090' = 'lgandgps64.inf'
    '73c58393c209d849db690e65b1248ba276e0d37e2ed2d0cd7b6dd524e6fff23e' = 'lgandmodem64.inf'
    '3146f721ddb55063533da6e237f0c61005cadf1d05766f24144cad02277fd56a' = 'lgandnetbus64.inf'
    '036a8e0c5d69f617851ac3139e4d3cb23a5c5ea4465bb608e0504e7c18f7bde5' = 'lgandnetdiag264.inf'
    '9b352f7fd8956da5e19cfa2e43dce2f2114e573ab82f07460cab8a4cf309127b' = 'lgandnetdiag64.inf'
    '33c681410ac337a66521ab150a48de867da7ef35a05251ec93f0028d5c97cfe1' = 'lgandnetgps64.inf'
    'fc984340ac273f806eaabf18fb4746c6053a1c347e47f6c45061a691a4a3a191' = 'lgandrmnet64.inf'
    '41b08032f29643df8267bfd6fc942d1754c5dfc41fd2f8dfdbc816cbbc8726b7' = 'lgccmx64.inf'
    '1a88a0594a79b9a100e5d8027bef20bb8bd54fea2fa650d507a52c6c0d4b2149' = 'lgwnusb64bus.inf'
    'ca84515d7e01b26db16d52a55297aaf6eb020234e0d73acb453b369ca9a53b50' = 'lgwnusb64modem.inf'
    '499c0769f7691c8075173ddeb3ed4c3c31e6f957bb34d378e60e752305b01a8a' = 'lgwnusb64ndis62.inf'
    'c1c52ceccd9ad0dd0709bc5dad6148a22731190f67427d45b69cabba8ac5770e' = 'lgwnusb64ser01.inf'
    'b302f01cf75e199824082d147d7c0d6be175ea525af78e94bad789fac990d67f' = 'lgwnusb64ser02.inf'
    '8a36ec654dcd9aa70d73b465e762906d2f4c26235fdc54ad6ac45a2de5ebae19' = 'lgx64bus.inf'
    'a4b4715b93a83600cb999731759d34258689c87cf494fde618e0b1b0b7cd7cad' = 'lgx64diag.inf'
    'e19f0252d74543c6054f5d4d90a7c21050b464ecfe9e017a6b81ac26faab17bd' = 'lgx64gps.inf'
    '3000777455aefa844333595de8db94b8e131fcacb9f846863092a7c92d2954f5' = 'lgx64modem.inf'
    '7e83acd0674d6a05d3647ba172653d024ba7c0b6f9492d95404369056d5c290a' = 'massfilter.inf'
    'ab1ea0a92bd3f2917930eb0208f3fbc9688eac1ab4d093fe5b6646b8f11faa8d' = 'massfilter.inf'
    'b31bf9278e623027acf0f6b6eed498e7b1cfd0b66efb4547cc3bde5e100e1a8b' = 'massfilter_hs.inf'
    '894252adeb1720e43a9077e6716183fe90991fe17d24518e5e7f585d02fc9ef8' = 'mobilerecovery.inf'
    '555876c08cf46eec04cc40fc6acf70065340b7ff8e6ba72323af29e15321097e' = 'modem_driver_dev.inf'
    'bc731c471b4801e06fb9e41d4b6bc706f44861589350990978c761588237e6ba' = 'motccgp.inf'
    '50ba3ed7c09570bdfc95d3ef581bfc3496b0bbb6b2b9bb988b4897ef75c68a3c' = 'motport.inf'
    'c0fc3d0ff13d3bccede79360d920c61b8271316ba1cea14e2f7fe5422871c15a' = 'motusbdevice.inf'
    '6db20d1374088a64b5a435189e3cbf1c0f30496d4a2c80346bc904605f3d0261' = 'netaapl64.inf'
    'ac2d201cfcd14658859357605ddda855b6f49dcb051409e45112b06d7db0e215' = 'netadapter.inf'
    '21057eb6a2d0075c8213502c621f381ba48b343858a568969eea28e220c4484b' = 'nrtap.inf'
    '3a4b376ecde19898ee2b668facf32d330d0442c58d967403af347191200b8b7e' = 'nvppc.inf'
    'fa56f77404e9fa7723d95a493f206f1bfd2644d83af984b92a45c94a2ea4f7e5' = 'oemvista.inf'
    '0f51c1e1409b3b6e6014d0a556fdea48bf108c4835f19e5b62249691b880c92c' = 'qcfilter.inf'
    '11b5e736f7100d43d366cd757b8a6386f1b2447d6263901b28896c680583ea18' = 'qcmdm.inf'
    'a219141df8c11e64565eb464152c5dbce4e8fe362f410637bb9bb325dc100842' = 'qcmdm.inf'
    'a4c4a47ea7f43306b173a7673b769916fed9461d24bc1457ab8f8a8d4996e5d4' = 'qcmdm.inf'
    '1bcea203b748e1e2128be5ce6f4cba570564fe1a87c64961884c0c842449addd' = 'qcnet.inf'
    'e6e24e5330fe5c4532e5ce5642c73721f310b57035b5765624a27dbaa3d5bb7a' = 'qcnet.inf'
    '35364a4108a70b99be8cf95a6d0092c27b650c14bc998f969a51a6c711d62e16' = 'qcser.inf'
    '4e8de7657feaa04b7c37785ef0633c07a4052657250a079b6b66481b67994ccc' = 'qcser.inf'
    'df6732c72386b83c127baae1213a74e592228c0d1b0ef9b3f67287a65f167eb1' = 'qcser.inf'
    '5d5a495b6d51cff2d842d4010c5bf76c3c5d9f5ce8c26c3f638575d9e6558ed8' = 'qcwwan.inf'
    '606b5cb200890051d3839814682c06f5b61006faa78e31ae092aebf5a1fc7d84' = 'qdbusb.inf'
    'e1da84c0fda24b913d6fa13196666c1b68d7e1d97fa1e99b6e9912420999b808' = 'qdbusb.inf'
    '50e32f187258906e8f8e5da4e8c646359142c03ed6e71d41c0df834fdd11992b' = 'rimserial.inf'
    '3f6c73f3723a5a3f7b70bc808d713a8fdc740605a9405ae5602d601f3f87185b' = 'rt25cx21x64.inf'
    '533f1514a37da064beba634a1fadc88b9b965ea1002a49632105fa509286f272' = 'rt25cx21x64.inf'
    '7c05b67309ab77d31a260f20ea4a18f96e6142c9afbdea48d384697c786c7b6b' = 'rt25cx21x64.inf'
    'd8caaacfaa171a5327713123640f780ccb77d376c96415269cf92181e4f4110e' = 'rt25cx21x64.inf'
    '2495f3a4b8b33d7e5e08edf510fff8e948bc6bc802dd5d54c09e659cfd8731d5' = 'rt640x64.inf'
    '7ecc4491b7c82116d84715682f5214bc5c0c44bff1b53dbd9c0c0ce0c58f2d25' = 'rt640x64.inf'
    'b97e0bb64a2abfb215ce4f70fdf493cd4a5ff168695c09143ac8b1173a5bfdf8' = 'rt640x64.inf'
    'f7d694bdb9259950f6813d675a86d47168d0e1f568a35a10048bc3dff0e10125' = 'rt640x64.inf'
    'ae2a93c9585c42af32671fad50af2736f0d4ab4d1261b04d80b567301e0eb4ea' = 'rtsuerallpidvid.inf'
    '091d806527f84a49c2799b6d87e4ed903e7a0484699bc63485c10de3fbc7ba72' = 'scicmpst.inf'
    '0282556334508346adc0757b38dc0b5ec194c81db735e723dae6262f63f01030' = 'sciu2s.inf'
    '99dad2b4b3e3c82547842b066b997cab5b291feae6ec9d409a1b579eb3d2869d' = 'secubus.inf'
    '59151f133ffaa07460777febf4b233d7d2a993c4b90b26e3f81e38af84b1cae5' = 'secumdm2.inf'
    '36529fbd5e936ea18604aa3b230d0d48f7a62304369696130830b48641f16b8f' = 'ser2pl.inf'
    '5674580c25262d8acc019d888f89c7d168f7f67061b20c419e72c1f33ffb1e53' = 'ss_bbus.inf'
    '6503033642898fc267703df4e32114ba1f865a44df89aaf83168642d45f321bf' = 'ss_bmdm2.inf'
    '9b9e76e92bf31763c8931cfb0cd64b537947d59d6448c8573a832981ff638751' = 'ss_bsdm2.inf'
    '9f707b0f1f7b3c4505f146705d82e0a9a69250b7ffbe29dd8abab82ef25e3367' = 'ss_bus.inf'
    '1509d77946343bf3eaea276e4df77408954b297f3059001b4742f1168a462ca4' = 'ss_conn_usb_driver.inf'
    'cc2b85aba1a3167252aa8ec158e629721dcfc612d521de0e4a146a614133435e' = 'ss_conn_usb_driver2.inf'
    '202aae7d67758c4422815cea89682d80ea76a57a7882b12fa0b6d8ba31410f1d' = 'ss_mdm2.inf'
    '9a4502893a3d52e6c0f6799499a51e4ea36fa91691dd65755710c81bb40a78f4' = 'ssadbus.inf'
    'a71d20d1657ab9f846320c7f4e714cf9734c2a9d175aae9be24df24f89fa2b13' = 'ssadmdm2.inf'
    '5e15676a288872f4674caa5d3ab35e1f2dfe701e59808c367ba25a84a00d5f55' = 'ssadsdm2.inf'
    '74b6ae59b522c95241177f6c8f4b64a64b65dbd9dd880375812519956c581fd1' = 'ssaebus.inf'
    'ead8daec96355f7ff76bd186bdf0f487e5d0523ad89407c266e6decf9090383e' = 'ssaemdm2.inf'
    'b087f44d6b6c08a4bbc36c0e4b3a7390682b7008bed7af1b77f815f330eb424b' = 'ssaeunic.inf'
    'c53334b9c4b9f9708582be225ba15cdc7a1903a3bc6b17b5ffd4ef517aa090bf' = 'ssbcbus.inf'
    '627e1be72537c346c2258e237656144ca85811e79f184a014fd76d30972a1c73' = 'ssbcmdm2.inf'
    '3fda76d211149a69c842219264b11168d0bdf7a3c08e50677e5b86caf3a67e49' = 'sscdbus.inf'
    'a6b3901e6c3c0c4a8ac98cc2d140d00d77cd1578162200e1e1a14a05ecbc2c52' = 'sscdsdm2.inf'
    '59beda9a40dd631d84038a2cb7cee5d8237b6bf142e01195363b0cfb12dd861f' = 'sscdw2k.inf'
    '293a0dd08eb6435e9594901a6cbf167531bebcfa552d4929fb9470219f10dc5b' = 'sscebus.inf'
    '2efe5147e354951b5edea8a57b1ac2bdb1473c19fbb33a32a45e8d6bb7335fdc' = 'sscemdm2.inf'
    '3ac2ec552f292786ca47fe622fd52b99cf6a67ff42c2b60f9e14d5adf08124a1' = 'sscesdm2.inf'
    'd4195926a1e1f051d1348a90bf1475c74cb0cf58d6f2a5e6650e452efa9024f2' = 'ssdudfu.inf'
    '90bc6e3f7dc554b0ddcf09019766eada94cbce9d51c9a333d1dcb1698788eac4' = 'ssecbus.inf'
    '786eb4620841cbc4b7f8bf958064fe6236dab51ee164a775e39fad6e1cfb1dbd' = 'ssecmdm2.inf'
    '01bc69d3923a7ae754a5f1103d7e4d6b483b456a6da69c2d8827ac9387035136' = 'ssecndis.inf'
    '437bdacde14f217099662e4c2fbbdb8fb28d9609020d4052e6a5d72543188fa5' = 'ssecobx2.inf'
    '77e79613cfcffc20edf35d63f62c22a1ec2abafbe446ff6e3d9e506214aff7b5' = 'ssecsdm2.inf'
    '1e2e77af694560835169973d659247a8e077e338616a90235a159ff1a4b8c3b6' = 'ssecunic.inf'
    '043fabffcf850af4cd4b6d459af3eb6cb7f3bfdf3cc12b87dbe57fc62c84fea6' = 'ssm_bus.inf'
    'fc5631384994a9e34ee8427788d3526f31945284799934b088954241869f45c1' = 'ssm_mdm2.inf'
    'fbead878d99a292085f4b6342a0552017cf8f1de5e46bee09099af059132bddf' = 'ssm_ser2.inf'
    '198dcd729b049b1a73854131fa7fc29459f8fe9a757a1ab7b06c23011d831cb3' = 'sssdbus.inf'
    '09ca65a0b4c234d332b4b22310a407e07f294585fb2e57339943f579b91cfcf6' = 'sssdmdm2.inf'
    '43a9b89e1b193679329ca43aa8d82fa5280032a0b420e94f0fbbd9ee413129c3' = 'sssdobx2.inf'
    '810e7707144e6f41d1f2af8c390628b1eaabfc7f5b23ea4cf4a06b09cbbb7754' = 'ssudadb.inf'
    'aa208acb8548e5d8c6007083a76af5026cc87ba5ec42f3bd3ad3086c49735a17' = 'ssudbus.inf'
    '97397d0976ef46b82d9936b7319d0dc02a65bfd73e7a2ac16ee1fa2976492454' = 'ssudmdm.inf'
    '75bc3b57175891221925d6c5dac390689ebb34a502468817ef83eeadd1bae599' = 'ssudsdb.inf'
    '3cf571733830941c8a094468cd6fdd1dc09dca55f3dd11c723fd7d695be21d77' = 'ssusbdownload.inf'
    '2a335a0919af15d3d8f7d70bad61771b7fa9b3dee76a35369cbb003838750da3' = 'swhsmdm00.inf'
    'ec70b75ae9b63b5be197b06f56ec3c4910f2aef76a23f2d699af4f064414cd42' = 'swhsnm00.inf'
    '9a6269e90369521383083876677fa13051a2db42eb6ef282d9b3aa0628170a41' = 'swhsser00.inf'
    '1d93f1350fc27bd9257527ce5b82ba959704d20d355715e58e3bcea8445fa50c' = 'swiwdmbus.inf'
    '6589d46b9600871b53bb206fe17cd564af37744663c8750b5173777bd4853732' = 'swuser00.inf'
    'a817b0e8a669d5acaf2ddfbc95acf2a1213b092b44dc896a0ee4a5301d06ebc3' = 'teamviewervpn.inf'
    '4ee741672203a0246c9e0f11394f9640a9d3ce919c3e47877c2984c680b0697a' = 'tusbd.inf'
    '620f69a288599195105932dd0e735172c1fb9b5463b8f1dacf6a42f35da044f3' = 'usb2sersv3.inf'
    'edea577e694efceec5b26d745fff8125e9fc8a78cacd7365e77ef35031ebc49b' = 'usbaapl64.inf'
    '4f7643005c10b60b006f08d2241f90c288d368a6f0ebc8b67c46980dc85866de' = 'vhsd_usb.inf'
    '00dc90aa872a10f851a432b7cdb5fef7084dff898dd46a33c45cf7333bdda6a0' = 'via_usb_ets.inf'
    '26f844d3c338d6cc7bc63743af430d45a1918a85a0595308eec8fc23dd18a513' = 'via_usb_hub.inf'
    'ac296ee8bf625eb8fba84d5d41d4311d16b1484d571d169b4bf843fd33349453' = 'via_usb_modem.inf'
    '94e211eaae4d7f56956eb3652b7cb2ca6891175657931e1c35cb83e276ecdf8d' = 'viahsets.inf'
    '4a6c657b114b39384882dcd0758dd5af7e13a10f0a91b4435e9c0f197bb14a82' = 'viahsmdm.inf'
    '94d3fd35e92e90dec7c9e0f7ae99ee04724001308b1682f4bc66b91b32988c02' = 'viahsser.inf'
    '4796224ac79c0a09d2afd2f3f9d2f0518a9444b78240814601d3a8dbc55d19b6' = 'vmusb.inf'
    '97ba0be15a5d38f7b3573c6e0fb61d532172d2993d816dbfa298046441658288' = 'vuhub3.inf'
    'bc569d36daee86c0451429e6a319f4fe1c89f8093bd30cadeeb850289a5ac263' = 'wceis.inf'
    '0181e3af3e45efd36fa74de8245103c2c93ffc01e896dd4235f55d89e26d64b3' = 'wintun.inf'
    '079e58e9b00de894557bae8feb40cc578070376a52971bd733d74e8955b3b126' = 'wireguard.inf'
    '7cb771001503089383ef84a1ad795df800c3b6f810225b9d9a7f2889d360b7de' = 'wtptp_winusb.inf'
    '93a60b14ad973a8e9526484c53f6e732cd9a013d2edd20b4673211c6e738927b' = 'zghsser.inf'
    'd0f4caf6f60d4e14eb3c2d8a6b918b90ac0fa308ff2470bc9ad05afbf5c4a88f' = 'zte_cdc_acm_com.inf'
    '987c59548df3b5442d202ebc2c6e49ed8fe57ce91f736e1ba9032b6235d123f7' = 'zte_cdc_acm_modem.inf'
    '2e7952e5ca9c9f88f6410c9932a135de1304822775898e42eecf4ba4b8ffa63f' = 'zte_cdc_ecm.inf'
    'd310c57f321bf1411149c8e8e9dab972402fe6d6b9f534dbb35a4360b263db97' = 'zte_ecm_enum.inf'
    '0d212d6ecced02fa1f72ec57523ab7eb7454d9d9078262a4ad3c47453f2efacd' = 'zte_modem.inf'
    'a5972018d2350d2c35b6485308cee80b3a0aa492e048ead282378e15f34fe1ea' = 'zte_usbser.inf'
    '9403c5058c519f251d9878204b52af7732ad7eb4f8ffb94061366017ea42726e' = 'zte_wcpo.inf'
    'd21e346769feabe9c1bbebb5625685fd75868b951eff5a7090ab3a74442fdcb1' = 'zte_winusb_xp.inf'
    'fcd2633073a944a3906e1c2c273392da8357e85c6bf61a8258092130159d1f7a' = 'ztembbmsd.inf'
    '6dc8e21209ec3112b5f07b61e92697d36f188c8578587906cebbd58b7e172a72' = 'ztembbusbser.inf'
    'b47d62602632688b93db8375cc5d770ed920fc6cd37eaa014244ca0db55c8afc' = 'ztenet.inf'
    '163d2f2a57ec03a0fb419152d308f7b9c6b29a9de7735bf9529553407b848c40' = 'zteser.inf'
    'c6e44e50dfe6e040408b2ca53af781c7726a8a04a54f7cd31af7ff15e217e0f1' = 'zteusbfilter.inf'
    '0883bc8e0203ceb7490ec808b0dd1f6f896cc2dc2d724e81ac2d6d8a54100a32' = 'zteusbfilter1021.inf'
    'dc1a43dcac49b22d2dd14fc43427b2d510a298f2b96f62882955eaf15fe0d118' = 'zteusbgps.inf'
    '340fb2a1b4feb7fbff17b6d92c273cd9d37b8c86fb0ddb7c5e6482f0bfd7bea1' = 'zteusbmodem.inf'
    'd7702e3f07e2aac6b34a9dc00a8cd85d110e5a23f09c00a16db160fd4047462c' = 'zteusbmodem.inf'
    '70a73844d3cdbdbff29832d1e72c2be9ce35c54c39383f04347a9d9526c9b1e1' = 'zteusbnet.inf'
    'c743e1a1487d44feba1ae840dddc8d1587fa869fb07c8622b5c2920b1b6e44c0' = 'zteusbnet.inf'
    'd2de491e4ac1dee5be93cb4df5d485e32c495179e0011f234ffa0ebad5cddbd1' = 'zteusbnet.inf'
    '8176bb7142adbb54a5a747374e016c062c516f43309585c8e468fbe7aaad9f1d' = 'zteusbnetqn.inf'
    '7b7b20cc0a5cdb2dd5a738e9433e49522a2ad987a5423606aba1b19bdc1702b1' = 'zteusbnetqn4025.inf'
    '22f0525fd565bb6efe23d73f55d0c299d974cee7829ffc09ed6c093faca78283' = 'zteusbnmeaext.inf'
    'cff3153e0b42e631f6feea52c623f15bcdada1ed43555be55b8c1d32e1c1f6eb' = 'zteusbnmeaext2.inf'
    '2be5f456f0af9d0f05901b1d4a4f7893ebcd79cbed63ba9c257e4ecd14f5b1da' = 'zteusbser.inf'
    '34ffb0f94e7fab1796ca81924fdc3d122da8d17e92f5893c0d6adfa91fb11253' = 'zteusbser.inf'
    '4e645a6809332141a30bf061ed4ea3821c4f6689c506382876a1fa386c426258' = 'zteusbvoice.inf'
    'c368a636bcb2f1afd0c897ddbe63ec36c2d1ed01eff40f93b08244023650a3f9' = 'zteusbwwan.inf'
    '06812c4e105ed24f175c700d0914b116b6fd32a2e0dd74ec27e7bf2d97c13c38' = 'zteusbwwanor.inf'
    'a46c2a33fbda5ee02964446f525cfeb278fd3eb64fc05e6d89a206cdfe240254' = 'zteusbwwanq.inf'
    '40c9ea4ff493ba0602ec1ec0c749922605f87565008223ec891a9baff3c4b3e3' = 'zteusbwwanqn.inf'
    '786996e3d3d9f80fca41b489ec2c7bfec228a66da61df85739ab92da81ceeef1' = 'zxicser.inf'
    'bbb33190f02893b0d8a8a7f42ae1a25f21c17d13cd6ccb888119df6f8c88214e' = 'zxicser.inf'
}

# 이전 도구가 C:\adb에 복사한 platform-tools의 파일.
$LegacyAdb = @{
    'AdbWinApi.dll' = 'db92f418f6c384faeebccadbc592fb339af3d51ecfec3ec04bd3572080247bae'
    'AdbWinUsbApi.dll' = '3ba13420d47c60d958e0d5b333440f9895704879bb7c983b55f195717f621a3e'
    'NOTICE.txt' = '51fad5f1496aad5b898f3e2526c433fd6a996d7a11e78a3b35879f4807e3ae00'
    'adb.exe' = '0e606318957baac81b997ccd8ee4bcdff79964a9921da07c716aea3e8d856af7'
    'etc1tool.exe' = '4098e5956505f29009e0829ef3abb0abc4978782745592e0dc3745f81a55fd7e'
    'fastboot.exe' = 'e1b1537a9f5e73c746a96f6f2fe3461477320867a4206b7ece138ac1aeef5300'
    'hprof-conv.exe' = 'f4ce4101a77e18f1ff299a6e6d94d3eb5f89463146468d5b44614b733fbff8c0'
    'libwinpthread-1.dll' = '06e94287b2025b22d6c6665a3a49f20bd115a301db0e5635931e041b41f25dec'
    'make_f2fs.exe' = 'ed6e762be32aea0c05e21471bd3cb8db78c567fc0fb7097774a2748d5d82ffae'
    'make_f2fs_casefold.exe' = '8c164e61ae61879332dc00f4144ab21816f9950a1f8914dcb2f542142f4a6a50'
    'mke2fs.conf' = 'ad58a58dcdd24d85055814ca9cac67db89d4e67c434e96774bdce0d0a007d067'
    'mke2fs.exe' = 'bdc5929f0ef3e3eb10ef0ff20d3f28449680772813c751fc0038c9029666f4d2'
    'source.properties' = 'a2abc4b12c27a0661ff872eb090c23bdc8d3cace2809359d21f30ff247153dfa'
    'sqlite3.exe' = '5c39f4b5e0032d8d95df295ac5436c81e0275cf9b04ee5590223684d1ba339d9'
}

# 화면 언어가 한국어가 아니면 영어로 보인다. 다른 언어의 Windows 콘솔에는 한글 글꼴이 없을 수 있다.
$Korean = (Get-UICulture).Name -like 'ko*'
function Select-Text([string]$Ko, [string]$En) { if ($Korean) { $Ko } else { $En } }

# 화면에 보이고 기록 파일이 있으면 함께 적는다. 기록에는 이 도구의 폴더와 사용자 폴더의 이름을 남기지 않는다.
$LogFile = ''; $LogRoot = ''
function Write-Text([string]$Ko, [string]$En, [string]$Color) {
    $text = Select-Text $Ko $En
    if ($Color) { Write-Host $text -ForegroundColor $Color } else { Write-Host $text }
    if (!$LogFile) { return }
    $line = $text.Replace($LogRoot, (Select-Text '<정리 도구 폴더>' '<cleanup tool folder>')) -replace '(?i)([a-z]:\\Users\\)[^\\"]+', '$1***'
    # 백신이 파일을 잠그는 등 기록하지 못해도 제거를 계속한다.
    try { Add-Content -LiteralPath $LogFile -Value $line -Encoding UTF8 } catch { }
}

function Get-Sha256([string]$Path) {
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Test-Administrator {
    $user = New-Object Security.Principal.WindowsPrincipal ([Security.Principal.WindowsIdentity]::GetCurrent())
    $user.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

# 외부 프로그램을 실행하고 종료 코드를 돌려준다. 시험에서 바꿔 끼운다.
function Invoke-Tool([string]$File, [string[]]$Arguments) {
    $quoted = $Arguments | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }
    $process = Start-Process -FilePath $File -ArgumentList $quoted -Wait -PassThru -NoNewWindow
    $process.ExitCode
}

# 지금 연결된 장치가 쓰는 드라이버의 이름(oem*.inf).
function Get-DriverInUse {
    $devices = @(Get-CimInstance Win32_PnPSignedDriver | Where-Object { $_.InfName })
    if (!$devices) { throw (Select-Text '연결된 장치의 드라이버를 읽지 못했습니다.' 'Could not read driver details for connected devices.') }
    $inUse = @{}
    foreach ($device in $devices) { $inUse[$device.InfName.ToLowerInvariant()] = [string]$device.DeviceName }
    $inUse
}

# 연결한 적이 있는 모든 장치가 쓰는 드라이버와 장치 이름. 지금 연결하지 않은 장치는 위의 목록에 없다.
function Get-KnownDevice {
    $known = @{}
    foreach ($key in Get-ChildItem -Path "$DeviceKey\*\*\*" -ErrorAction SilentlyContinue) {
        $driver = [string]$key.GetValue('Driver')
        if (!$driver) { continue }
        $class = Get-Item -LiteralPath "$ClassKey\$driver" -ErrorAction SilentlyContinue
        $inf = if ($class) { [string]$class.GetValue('InfPath') } else { '' }
        if (!$inf) { continue }
        $name = [string]$key.GetValue('FriendlyName')
        if (!$name) { $name = [string]$key.GetValue('DeviceDesc') }
        $inf = $inf.ToLowerInvariant()
        if (!$known.ContainsKey($inf)) { $known[$inf] = @() }
        # 이름은 '@oem1.inf,%번역 이름%;이름'으로 적혀 있을 수 있고 뒤에 ';(인수)'가 더 붙기도 한다.
        $name = $name -replace '^@[^;]*;' -replace ';\([^;]*\)$'
        if (!$name) { $name = $key.PSChildName }
        $known[$inf] = @($known[$inf]) + $name | Sort-Object -Unique
    }
    $known
}

# Device는 지금 연결된 장치, Known은 전에 연결한 장치의 이름이다.
function Find-LegacyDriver {
    $inUse = Get-DriverInUse
    $known = Get-KnownDevice
    foreach ($file in Get-ChildItem -LiteralPath $InfFolder -Filter 'oem*.inf') {
        $original = $LegacyInf[(Get-Sha256 $file.FullName)]
        if ($original) {
            $name = $file.Name.ToLowerInvariant()
            [pscustomobject]@{ Name = $name; Original = $original; Device = $inUse[$name]; Known = $known[$name] -join ', ' }
        }
    }
}

function Find-LegacyAdb {
    if (!(Test-Path -LiteralPath $AdbFolder -PathType Container)) { return }
    foreach ($name in $LegacyAdb.Keys) {
        $path = Join-Path $AdbFolder $name
        if ((Test-Path -LiteralPath $path -PathType Leaf) -and (Get-Sha256 $path) -eq $LegacyAdb[$name]) { $path }
    }
}

function Split-SystemPath([string]$Value) {
    $keep = @($Value -split ';' | Where-Object { $_.Trim().Trim('"').TrimEnd('\') -ne $AdbFolder })
    $keep -join ';'
}

function Get-SystemPath {
    $key = Get-Item -LiteralPath $EnvironmentKey
    [string]$key.GetValue('Path', '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
}

function Get-InstalledProgram {
    foreach ($key in Get-ChildItem -LiteralPath $UninstallKeys -ErrorAction SilentlyContinue) {
        $name = [string]$key.GetValue('DisplayName')
        if ($name) {
            [pscustomobject]@{
                Name    = $name
                Version = [string]$key.GetValue('DisplayVersion')
                Quiet   = [string]$key.GetValue('QuietUninstallString')
                Id      = $key.PSChildName
            }
        }
    }
}

# 이전 도구가 설치하는 버전만 고른다. 묶음 설치 프로그램이 있으면 그것을, 없으면 구성 요소를 하나씩 제거한다.
function Select-Program($Programs, [string]$Bundle, [string]$Parts) {
    $found = @($Programs | Where-Object { $_.Name -match $Bundle -and $_.Quiet })
    if (!$found -and $Parts) { $found = @($Programs | Where-Object { $_.Name -match $Parts -and $_.Id -match '^\{[0-9A-Fa-f-]{36}\}$' }) }
    # pip은 Python 본체가 있어야 제거되므로 먼저 한다.
    $found | Sort-Object { $_.Name -notmatch 'pip' }
}

function Find-RunningPython {
    $folder = Join-Path $env:ProgramFiles 'Python312'
    @(Get-CimInstance Win32_Process | Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith($folder + '\', 'OrdinalIgnoreCase') })
}

function Remove-LegacyDriver($Drivers, [string]$Backup) {
    $pnputil = Join-Path $env:windir 'System32\pnputil.exe'
    $changed = Select-Text '목록을 만든 뒤 바뀌었습니다' 'changed after the list was made'
    $result = @{ Removed = 0; Failed = @(); Reboot = $false }
    foreach ($driver in $Drivers) {
        $path = Join-Path $InfFolder $driver.Name
        Write-Text "  $($driver.Name) ($($driver.Original))" "  $($driver.Name) ($($driver.Original))"
        try {
            # 목록을 만든 뒤 같은 번호를 다른 드라이버가 쓰게 됐으면 지우지 않는다.
            if (!(Test-Path -LiteralPath $path) -or $LegacyInf[(Get-Sha256 $path)] -ne $driver.Original) {
                $result.Failed += "$($driver.Name): $changed"
                continue
            }
            $folder = Join-Path $Backup $driver.Name.Replace('.inf', '')
            New-Item -ItemType Directory -Path $folder -Force | Out-Null
            $code = Invoke-Tool $pnputil @('/export-driver', $driver.Name, $folder)
            if ($code -ne 0 -or !(Get-ChildItem -LiteralPath $folder -Recurse -Filter '*.inf')) {
                $result.Failed += "$($driver.Name): " + (Select-Text "백업하지 못해 지우지 않았습니다 (종료 코드 $code)" "not removed because the backup failed (exit code $code)")
                continue
            }
            $code = Invoke-Tool $pnputil @('/delete-driver', $driver.Name, '/uninstall')
            if ($code -in 3010, 1641) { $result.Reboot = $true }
            if (Test-Path -LiteralPath $path) { $result.Failed += "$($driver.Name): " + (Select-Text "지우지 못했습니다 (종료 코드 $code)" "could not be removed (exit code $code)") }
            else { $result.Removed++ }
        }
        # 하나가 실패해도 나머지를 계속하고, 끝에서 백업과 되돌리는 방법을 알린다.
        catch { $result.Failed += "$($driver.Name): $($_.Exception.Message)" }
    }
    $result
}

# 이전 도구의 adb.exe로 실행 중인 프로세스만 끝낸다. 이 폴더의 파일은 다른 계정이 바꿀 수 있어 adb.exe를 실행하지 않는다.
function Stop-LegacyAdb([string]$Path) {
    foreach ($process in @(Get-Process -Name 'adb' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $Path })) {
        # 끝내지 못하면 파일을 지울 때 실패로 알린다.
        try { Stop-Process -InputObject $process -Force; $null = $process.WaitForExit(10000) } catch { }
    }
}

function Remove-LegacyAdb($Files) {
    $adb = Join-Path $AdbFolder 'adb.exe'
    if ($Files -contains $adb) { Stop-LegacyAdb $adb }
    $failed = @()
    foreach ($file in $Files) {
        try {
            # 목록을 만든 뒤 바뀐 파일은 지우지 않는다.
            if (!(Test-Path -LiteralPath $file -PathType Leaf) -or (Get-Sha256 $file) -ne $LegacyAdb[(Split-Path -Leaf $file)]) {
                $failed += "${file}: " + (Select-Text '목록을 만든 뒤 바뀌었습니다' 'changed after the list was made')
                continue
            }
            Remove-Item -LiteralPath $file -Force
        }
        catch { $failed += "${file}: $($_.Exception.Message)" }
    }
    # 사용자가 넣은 다른 파일이 있으면 폴더를 남긴다.
    # 이 폴더에서 연 명령 프롬프트가 있으면 지울 수 없다.
    try { if ((Test-Path -LiteralPath $AdbFolder) -and !(Get-ChildItem -LiteralPath $AdbFolder -Force)) { Remove-Item -LiteralPath $AdbFolder } }
    catch { $failed += "${AdbFolder}: $($_.Exception.Message)" }
    $failed
}

# 실행 중인 프로그램에는 알리지 않는다. 바뀐 PATH는 PC를 다시 시작한 뒤 쓰인다. 바꿨으면 이전 값을 적은 파일을 돌려준다.
function Remove-AdbFromPath([string]$Backup) {
    $before = Get-SystemPath
    $after = Split-SystemPath $before
    if ($after -eq $before) { return }
    if (!$after) { throw (Select-Text '시스템 PATH를 읽지 못해 바꾸지 않았습니다.' 'The system PATH could not be read, so it was not changed.') }
    $saved = Join-Path $Backup (Select-Text '시스템 PATH.txt' 'System PATH.txt')
    Set-Content -LiteralPath $saved -Value $before -Encoding UTF8
    $kind = (Get-Item -LiteralPath $EnvironmentKey).GetValueKind('Path')
    Set-ItemProperty -LiteralPath $EnvironmentKey -Name Path -Value $after -Type $kind
    $saved
}

function Remove-Program($Programs) {
    $result = @{ Failed = @(); Reboot = $false }
    foreach ($program in $Programs) {
        Write-Text "  $($program.Name)" "  $($program.Name)"
        try {
            # /quiet만 주면 묶음 설치 프로그램이 묻지 않고 PC를 다시 시작할 수 있다.
            if ($program.Quiet -match '^"([^"]+)"\s*(.*)$') { $code = Invoke-Tool $Matches[1] (@($Matches[2] -split '\s+' | Where-Object { $_ }) + '/norestart') }
            else { $code = Invoke-Tool (Join-Path $env:windir 'System32\msiexec.exe') @('/x', $program.Id, '/qn', '/norestart') }
        }
        catch {
            # Windows의 설치 캐시를 지운 PC에는 제거 프로그램이 없다. 나머지 항목은 계속한다.
            $reason = Select-Text '제거 프로그램을 실행하지 못했습니다. Windows 설정의 앱 목록에서 제거해 주세요.' 'the uninstaller could not be started. Remove it from the app list in Windows Settings.'
            $result.Failed += "$($program.Name): $reason ($($_.Exception.Message))"
            continue
        }
        if ($code -in 3010, 1641) { $result.Reboot = $true }
        elseif ($code -notin 0, 1605) { $result.Failed += "$($program.Name): " + (Select-Text "종료 코드 $code" "exit code $code") }
    }
    $result
}

function Confirm-Yes([string]$Ko, [string]$En) {
    (Read-Host "$(Select-Text $Ko $En) (Y/N)").Trim() -in 'Y', 'ㅛ'
}

function Start-Cleanup([switch]$List, [string]$BackupRoot) {
    Write-Text "`n이전 도구가 설치한 항목을 찾고 있습니다...`n" "`nLooking for items installed by the old tool...`n"
    $drivers = @(Find-LegacyDriver | Sort-Object { [int]($_.Name -replace '\D') })
    $kept = @($drivers | Where-Object { $_.Device })
    $unplugged = @($drivers | Where-Object { !$_.Device -and $_.Known })
    $unused = @($drivers | Where-Object { !$_.Device -and !$_.Known })
    $adb = @(Find-LegacyAdb)
    $path = Get-SystemPath
    $inPath = (Split-SystemPath $path) -ne $path
    # 사용자가 다른 버전의 ADB를 같은 폴더에 넣었으면 버전이 달라도 내용이 같은 파일이 있을 수 있다. 폴더와 PATH를 모두 남긴다.
    $adbExe = Join-Path $AdbFolder 'adb.exe'
    $ownAdb = (Test-Path -LiteralPath $adbExe) -and $adb -notcontains $adbExe
    $programs = @(Get-InstalledProgram)
    $dotnet = @(Select-Program $programs '^Microsoft \.NET SDK 5\.0\.408 \(x64\)$' '')
    $python = @(Select-Program $programs '^Python 3\.12\.4 \(64-bit\)$' '^Python 3\.12\.4 .+ \(64-bit\)$')
    $qpst = @($programs | Where-Object { $_.Name -eq 'QPST 2.7' -and $_.Version -eq '2.7.496.1' })
    $running = @(if ($python) { Find-RunningPython })
    $installed = Select-Text '설치됨' 'installed'; $missing = Select-Text '없음' 'not found'

    Write-Text "드라이버: $($drivers.Count)개" "Drivers: $($drivers.Count)"
    if ($unused) {
        $names = ($unused.Original | Sort-Object -Unique) -join ', '
        Write-Text "  사용하는 기기가 없음 $($unused.Count)개: $names" "  Not used by any device ($($unused.Count)): $names"
    }
    if ($unplugged) {
        Write-Text "  지금 연결하지 않은 기기의 드라이버 $($unplugged.Count)개:" "  Drivers for disconnected devices ($($unplugged.Count)):"
        foreach ($driver in $unplugged) { Write-Text "    $($driver.Original) - $($driver.Known)" "    $($driver.Original) - $($driver.Known)" }
    }
    foreach ($driver in $kept) { Write-Text "  사용 중이라 남김: $($driver.Original) - $($driver.Device)" "  Kept because it is in use: $($driver.Original) - $($driver.Device)" Yellow }
    if ($ownAdb) { Write-Text "ADB: $AdbFolder 에 다른 버전의 ADB가 있어 남깁니다." "ADB: $AdbFolder contains a different version of ADB, so it is kept." Yellow }
    else {
        Write-Text "ADB: $AdbFolder 의 파일 $($adb.Count)개, 시스템 PATH $(if ($inPath) { '등록됨' } else { '등록 안 됨' })" `
            "ADB: files in ${AdbFolder}: $($adb.Count), $(if ($inPath) { 'in the system PATH' } else { 'not in the system PATH' })"
    }
    foreach ($item in @(, @('.NET SDK 5.0.408', $dotnet)) + @(, @('Python 3.12.4', $python)) + @(, @('QPST 2.7.496', $qpst))) {
        $state = if ($item[1]) { $installed } else { $missing }
        Write-Text "$($item[0]): $state" "$($item[0]): $state"
    }
    foreach ($process in $running) { Write-Text "  실행 중: $($process.Name) (PID $($process.ProcessId))" "  Running: $($process.Name) (PID $($process.ProcessId))" Yellow }
    if ($List) { Write-Text "`n목록만 확인했습니다. 바꾼 것은 없습니다." "`nListed items only. No changes were made."; return }

    $hasAdb = !$ownAdb -and ($adb -or $inPath)
    if (!($unused -or $unplugged -or $hasAdb -or $dotnet -or $python -or $qpst)) { Write-Text "`n제거할 항목이 없습니다." "`nThere is nothing to remove."; return }

    Write-Text "`n제거할 항목을 묻습니다. Y를 입력한 항목만 제거합니다. 잘 모르겠으면 N을 입력하세요." "`nYou will be asked about each item. Only items for which you enter Y are removed. If you are not sure, enter N."
    Write-Text '제거하면 이전 도구를 사용할 수 없습니다. 다른 프로그램이 같은 드라이버나 Python, .NET을 사용하고 있으면 그 프로그램이 동작하지 않을 수 있습니다.' `
        'Removing these components will stop the old tool from working. Other programs that use the same drivers, Python or .NET may also stop working.'
    Write-Text "연결된 기기의 드라이버는 남깁니다. Xperia가 연결되어 있으면 이 창을 닫고 분리한 후 다시 실행해 주세요.`n" "Drivers of connected devices are kept. If the Xperia is still connected, close this window, disconnect it and run this tool again.`n"
    $selected = @()
    if ($unused -and (Confirm-Yes "사용하는 기기가 없는 드라이버 $($unused.Count)개를 제거할까요?" "Remove the drivers not used by any device? ($($unused.Count))")) { $selected += $unused }
    if ($unplugged -and (Confirm-Yes "지금 연결하지 않은 기기의 드라이버 $($unplugged.Count)개를 제거할까요? 위의 목록에 계속 사용할 기기가 있으면 N을 입력하세요." `
                "Remove the drivers for disconnected devices? ($($unplugged.Count)) If you plan to keep using any device listed above, enter N.")) { $selected += $unplugged }
    $doAdb = $hasAdb -and (Confirm-Yes 'ADB를 제거할까요? 실행 중인 ADB 서버도 종료합니다.' 'Remove ADB? A running ADB server will also be stopped.')
    $doDotnet = $dotnet -and (Confirm-Yes '.NET SDK 5.0.408을 제거할까요?' 'Remove .NET SDK 5.0.408?')
    $doPython = $false
    if ($running) { Write-Text 'Python 3.12.4를 사용하는 프로그램이 실행 중이라 제거하지 않습니다. 종료한 후 다시 실행해 주세요.' 'Python 3.12.4 is kept because a program is using it. Close the program and run this tool again.' Yellow }
    elseif ($python) { $doPython = Confirm-Yes 'Python 3.12.4를 제거할까요? 이 Python에 설치한 패키지는 사용할 수 없게 됩니다.' 'Remove Python 3.12.4? Packages installed in this Python installation will no longer be available.' }
    $doQpst = $qpst -and (Confirm-Yes 'QPST를 제거할까요? 이전 도구의 폴더에 있던 프로그램이며 직접 설치했을 수 있습니다.' 'Remove QPST? It came in the folder of the old tool, but you may have installed it yourself.')
    if (!($selected -or $doAdb -or $doDotnet -or $doPython -or $doQpst)) { Write-Text "`n선택한 항목이 없어 끝냅니다." "`nNothing selected. Exiting."; return }

    $backup = Join-Path $BackupRoot ((Select-Text '정리 백업 ' 'Cleanup backup ') + (Get-Date -Format 'yyyyMMdd-HHmmss'))
    New-Item -ItemType Directory -Path $backup | Out-Null
    $script:LogRoot = $BackupRoot
    $script:LogFile = Join-Path $backup (Select-Text '정리 기록.txt' 'Cleanup log.txt')
    $failed = @(); $reboot = $false; $savedPath = ''
    if ($selected) {
        Write-Text "`n드라이버를 백업하고 제거합니다." "`nBacking up and removing drivers."
        $result = Remove-LegacyDriver $selected (Join-Path $backup 'Driver')
        $failed += $result.Failed; $reboot = $reboot -or $result.Reboot
        Write-Text "드라이버 $($result.Removed)개를 제거했습니다." "Drivers removed: $($result.Removed)"
    }
    if ($doAdb) {
        Write-Text "`nADB를 제거합니다." "`nRemoving ADB."
        $failed += @(Remove-LegacyAdb $adb)
        # adb.exe가 남았으면 PATH도 그대로 둔다.
        if (!(Test-Path -LiteralPath $adbExe)) {
            try { $savedPath = Remove-AdbFromPath $backup } catch { $failed += "PATH: $($_.Exception.Message)" }
        }
        if (Get-ChildItem -LiteralPath $AdbFolder -Force -ErrorAction SilentlyContinue) { Write-Text "$AdbFolder 에 다른 파일이 있어 폴더를 남겼습니다." "$AdbFolder was kept because it contains other files." }
    }
    foreach ($item in @(if ($doDotnet) { , $dotnet }; if ($doPython) { , $python }; if ($doQpst) { , $qpst })) {
        Write-Text "`n프로그램을 제거합니다. 몇 분 걸릴 수 있습니다." "`nRemoving a program. This may take a few minutes."
        $result = Remove-Program $item
        $failed += $result.Failed; $reboot = $reboot -or $result.Reboot
    }

    if ($failed) {
        Write-Text "`n제거하지 못한 항목:" "`nItems that could not be removed:" Red
        $failed | ForEach-Object { Write-Text "  $_" "  $_" }
    }
    else { Write-Text "`n선택한 항목을 모두 제거했습니다." "`nAll selected items were removed." Green }
    Write-Text "백업과 기록: $backup" "Backup and log: $backup"
    if ($selected) {
        $command = "pnputil /add-driver `"$backup\Driver\*.inf`" /subdirs /install"
        Write-Text "드라이버를 되돌리려면 관리자 터미널에서 실행하세요: $command" "To restore the drivers, run this in a terminal opened as administrator: $command"
    }
    if ($savedPath) { Write-Text "바꾸기 전의 시스템 PATH: $savedPath" "System PATH before the change: $savedPath" }
    if ($reboot) { Write-Text 'PC를 다시 시작해야 제거가 끝납니다.' 'Restart the PC to finish the removal.' }
    else { Write-Text 'PC를 다시 시작한 후 사용하는 것을 권장합니다.' 'We recommend restarting the PC before you continue using it.' }
}

if ($LoadOnly) { return }
if (!$List -and !(Test-Administrator)) {
    Write-Text '관리자 권한이 필요합니다. 배치 파일로 실행해 주세요.' 'Administrator rights are required. Run the batch file instead.' Red
    exit 1
}
Start-Cleanup -List:$List -BackupRoot $PSScriptRoot
