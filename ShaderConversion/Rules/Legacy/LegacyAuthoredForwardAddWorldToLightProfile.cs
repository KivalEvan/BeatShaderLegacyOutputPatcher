using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Exact source packing and selector partitions; native light matrices stay unchanged.
    internal static class LegacyAuthoredForwardAddWorldToLightProfile
    {
        private static readonly HashSet<string> Contracts = new HashSet<string>(StringComparer.Ordinal)
        {
            "2019.3.15f1|16|1101803|240|64||DIRECTIONAL_COOKIE|",
            "2019.3.15f1|16|1101803|240|64||POINT_COOKIE|",
            "2019.3.15f1|16|1101803|240|64||POINT|",
            "2019.3.15f1|16|1101803|240|64||SPOT|",
            "2019.3.15f1|15|227|144|64||DIRECTIONAL_COOKIE|",
            "2019.3.15f1|15|227|144|64||DIRECTIONAL_COOKIE|_CUSTOMCOLORS_ON",
            "2019.3.15f1|15|227|144|64||POINT_COOKIE|",
            "2019.3.15f1|15|227|144|64||POINT_COOKIE|_CUSTOMCOLORS_ON",
            "2019.3.15f1|15|227|144|64||POINT|",
            "2019.3.15f1|15|227|144|64||POINT|_CUSTOMCOLORS_ON",
            "2019.3.15f1|15|227|144|64||SPOT|",
            "2019.3.15f1|15|227|144|64||SPOT|_CUSTOMCOLORS_ON",
            "2019.3.15f1|15|227|176|64||DIRECTIONAL_COOKIE,SHADOWS_SCREEN|",
            "2019.3.15f1|15|227|176|64||DIRECTIONAL_COOKIE,SHADOWS_SCREEN|_CUSTOMCOLORS_ON,_IMAGECC_ON",
            "2019.3.15f1|15|227|176|64||DIRECTIONAL_COOKIE|",
            "2019.3.15f1|15|227|176|64||DIRECTIONAL_COOKIE|_CUSTOMCOLORS_ON,_IMAGECC_ON",
            "2019.3.15f1|15|227|176|64||POINT,SHADOWS_CUBE,SHADOWS_SOFT|",
            "2019.3.15f1|15|227|176|64||POINT,SHADOWS_CUBE,SHADOWS_SOFT|_CUSTOMCOLORS_ON,_IMAGECC_ON",
            "2019.3.15f1|15|227|176|64||POINT,SHADOWS_CUBE|",
            "2019.3.15f1|15|227|176|64||POINT,SHADOWS_CUBE|_CUSTOMCOLORS_ON,_IMAGECC_ON",
            "2019.3.15f1|15|227|176|64||POINT_COOKIE,SHADOWS_CUBE,SHADOWS_SOFT|",
            "2019.3.15f1|15|227|176|64||POINT_COOKIE,SHADOWS_CUBE,SHADOWS_SOFT|_CUSTOMCOLORS_ON,_IMAGECC_ON",
            "2019.3.15f1|15|227|176|64||POINT_COOKIE,SHADOWS_CUBE|",
            "2019.3.15f1|15|227|176|64||POINT_COOKIE,SHADOWS_CUBE|_CUSTOMCOLORS_ON,_IMAGECC_ON",
            "2019.3.15f1|15|227|176|64||POINT_COOKIE|",
            "2019.3.15f1|15|227|176|64||POINT_COOKIE|_CUSTOMCOLORS_ON,_IMAGECC_ON",
            "2019.3.15f1|15|227|176|64||POINT|",
            "2019.3.15f1|15|227|176|64||POINT|_CUSTOMCOLORS_ON,_IMAGECC_ON",
            "2019.3.15f1|15|227|176|64||SHADOWS_DEPTH,SPOT|",
            "2019.3.15f1|15|227|176|64||SHADOWS_DEPTH,SPOT|_CUSTOMCOLORS_ON,_IMAGECC_ON",
            "2019.3.15f1|15|227|176|64||SPOT|",
            "2019.3.15f1|15|227|176|64||SPOT|_CUSTOMCOLORS_ON,_IMAGECC_ON",
            "2019.3.15f1|15|227|192|64|_DistortionSpeed:132:0:0:1,_Distortion:136:0:0:1|DIRECTIONAL_COOKIE,SHADOWS_SCREEN|",
            "2019.3.15f1|15|227|192|64|_DistortionSpeed:132:0:0:1,_Distortion:136:0:0:1|DIRECTIONAL_COOKIE,SHADOWS_SCREEN|_CUSTOMCOLORS_ON",
            "2019.3.15f1|15|227|192|64|_DistortionSpeed:132:0:0:1,_Distortion:136:0:0:1|DIRECTIONAL_COOKIE|",
            "2019.3.15f1|15|227|192|64|_DistortionSpeed:132:0:0:1,_Distortion:136:0:0:1|DIRECTIONAL_COOKIE|_CUSTOMCOLORS_ON",
            "2019.3.15f1|15|227|192|64|_DistortionSpeed:132:0:0:1,_Distortion:136:0:0:1|POINT,SHADOWS_CUBE,SHADOWS_SOFT|",
            "2019.3.15f1|15|227|192|64|_DistortionSpeed:132:0:0:1,_Distortion:136:0:0:1|POINT,SHADOWS_CUBE,SHADOWS_SOFT|_CUSTOMCOLORS_ON",
            "2019.3.15f1|15|227|192|64|_DistortionSpeed:132:0:0:1,_Distortion:136:0:0:1|POINT,SHADOWS_CUBE|",
            "2019.3.15f1|15|227|192|64|_DistortionSpeed:132:0:0:1,_Distortion:136:0:0:1|POINT,SHADOWS_CUBE|_CUSTOMCOLORS_ON",
            "2019.3.15f1|15|227|192|64|_DistortionSpeed:132:0:0:1,_Distortion:136:0:0:1|POINT_COOKIE,SHADOWS_CUBE,SHADOWS_SOFT|",
            "2019.3.15f1|15|227|192|64|_DistortionSpeed:132:0:0:1,_Distortion:136:0:0:1|POINT_COOKIE,SHADOWS_CUBE,SHADOWS_SOFT|_CUSTOMCOLORS_ON",
            "2019.3.15f1|15|227|192|64|_DistortionSpeed:132:0:0:1,_Distortion:136:0:0:1|POINT_COOKIE,SHADOWS_CUBE|",
            "2019.3.15f1|15|227|192|64|_DistortionSpeed:132:0:0:1,_Distortion:136:0:0:1|POINT_COOKIE,SHADOWS_CUBE|_CUSTOMCOLORS_ON",
            "2019.3.15f1|15|227|192|64|_DistortionSpeed:132:0:0:1,_Distortion:136:0:0:1|POINT_COOKIE|",
            "2019.3.15f1|15|227|192|64|_DistortionSpeed:132:0:0:1,_Distortion:136:0:0:1|POINT_COOKIE|_CUSTOMCOLORS_ON",
            "2019.3.15f1|15|227|192|64|_DistortionSpeed:132:0:0:1,_Distortion:136:0:0:1|POINT|",
            "2019.3.15f1|15|227|192|64|_DistortionSpeed:132:0:0:1,_Distortion:136:0:0:1|POINT|_CUSTOMCOLORS_ON",
            "2019.3.15f1|15|227|192|64|_DistortionSpeed:132:0:0:1,_Distortion:136:0:0:1|SHADOWS_DEPTH,SPOT|",
            "2019.3.15f1|15|227|192|64|_DistortionSpeed:132:0:0:1,_Distortion:136:0:0:1|SHADOWS_DEPTH,SPOT|_CUSTOMCOLORS_ON",
            "2019.3.15f1|15|227|192|64|_DistortionSpeed:132:0:0:1,_Distortion:136:0:0:1|SPOT|",
            "2019.3.15f1|15|227|192|64|_DistortionSpeed:132:0:0:1,_Distortion:136:0:0:1|SPOT|_CUSTOMCOLORS_ON",
            "2019.3.15f1|15|227|208|32|_texcoord_ST:192:0:0:4|DIRECTIONAL_COOKIE|",
            "2019.3.15f1|15|227|208|32|_texcoord_ST:192:0:0:4|DIRECTIONAL_COOKIE|_GRADIENT_ON,_REMOVEBLACKMAYBREAKTEXTURES_ON",
            "2019.3.15f1|15|227|208|32|_texcoord_ST:192:0:0:4|POINT_COOKIE|",
            "2019.3.15f1|15|227|208|32|_texcoord_ST:192:0:0:4|POINT_COOKIE|_GRADIENT_ON,_REMOVEBLACKMAYBREAKTEXTURES_ON",
            "2019.3.15f1|15|227|208|32|_texcoord_ST:192:0:0:4|POINT|",
            "2019.3.15f1|15|227|208|32|_texcoord_ST:192:0:0:4|POINT|_GRADIENT_ON,_REMOVEBLACKMAYBREAKTEXTURES_ON",
            "2019.3.15f1|15|227|208|32|_texcoord_ST:192:0:0:4|SPOT|",
            "2019.3.15f1|15|227|208|32|_texcoord_ST:192:0:0:4|SPOT|_GRADIENT_ON,_REMOVEBLACKMAYBREAKTEXTURES_ON",
            "2019.3.15f1|15|227|224|64|_texcoord_ST:208:0:0:4|DIRECTIONAL_COOKIE|",
            "2019.3.15f1|15|227|224|64|_texcoord_ST:208:0:0:4|POINT_COOKIE|",
            "2019.3.15f1|15|227|224|64|_texcoord_ST:208:0:0:4|POINT|",
            "2019.3.15f1|15|227|224|64|_texcoord_ST:208:0:0:4|SPOT|",
            "2019.3.15f1|15|227|240|32|_texcoord_ST:224:0:0:4|DIRECTIONAL_COOKIE,SHADOWS_SCREEN,_CUSTOMCOLORS_ON|",
            "2019.3.15f1|15|227|240|32|_texcoord_ST:224:0:0:4|DIRECTIONAL_COOKIE,SHADOWS_SCREEN|",
            "2019.3.15f1|15|227|240|32|_texcoord_ST:224:0:0:4|DIRECTIONAL_COOKIE,_CUSTOMCOLORS_ON|",
            "2019.3.15f1|15|227|240|32|_texcoord_ST:224:0:0:4|DIRECTIONAL_COOKIE|",
            "2019.3.15f1|15|227|240|32|_texcoord_ST:224:0:0:4|POINT,SHADOWS_CUBE,SHADOWS_SOFT,_CUSTOMCOLORS_ON|",
            "2019.3.15f1|15|227|240|32|_texcoord_ST:224:0:0:4|POINT,SHADOWS_CUBE,SHADOWS_SOFT|",
            "2019.3.15f1|15|227|240|32|_texcoord_ST:224:0:0:4|POINT,SHADOWS_CUBE,_CUSTOMCOLORS_ON|",
            "2019.3.15f1|15|227|240|32|_texcoord_ST:224:0:0:4|POINT,SHADOWS_CUBE|",
            "2019.3.15f1|15|227|240|32|_texcoord_ST:224:0:0:4|POINT,_CUSTOMCOLORS_ON|",
            "2019.3.15f1|15|227|240|32|_texcoord_ST:224:0:0:4|POINT_COOKIE,SHADOWS_CUBE,SHADOWS_SOFT,_CUSTOMCOLORS_ON|",
            "2019.3.15f1|15|227|240|32|_texcoord_ST:224:0:0:4|POINT_COOKIE,SHADOWS_CUBE,SHADOWS_SOFT|",
            "2019.3.15f1|15|227|240|32|_texcoord_ST:224:0:0:4|POINT_COOKIE,SHADOWS_CUBE,_CUSTOMCOLORS_ON|",
            "2019.3.15f1|15|227|240|32|_texcoord_ST:224:0:0:4|POINT_COOKIE,SHADOWS_CUBE|",
            "2019.3.15f1|15|227|240|32|_texcoord_ST:224:0:0:4|POINT_COOKIE,_CUSTOMCOLORS_ON|",
            "2019.3.15f1|15|227|240|32|_texcoord_ST:224:0:0:4|POINT_COOKIE|",
            "2019.3.15f1|15|227|240|32|_texcoord_ST:224:0:0:4|POINT|",
            "2019.3.15f1|15|227|240|32|_texcoord_ST:224:0:0:4|SHADOWS_DEPTH,SPOT,_CUSTOMCOLORS_ON|",
            "2019.3.15f1|15|227|240|32|_texcoord_ST:224:0:0:4|SHADOWS_DEPTH,SPOT|",
            "2019.3.15f1|15|227|240|32|_texcoord_ST:224:0:0:4|SPOT,_CUSTOMCOLORS_ON|",
            "2019.3.15f1|15|227|240|32|_texcoord_ST:224:0:0:4|SPOT|",
            "2019.3.15f1|15|227|256|144||SHADOWS_DEPTH,SHADOWS_SOFT,SPOT|",
            "2019.3.15f1|15|227|256|144||SHADOWS_DEPTH,SHADOWS_SOFT,SPOT|_CUSTOMCOLORS_ON,_IMAGECC_ON",
            "2019.3.15f1|15|227|272|144|_DistortionSpeed:212:0:0:1,_Distortion:216:0:0:1|SHADOWS_DEPTH,SHADOWS_SOFT,SPOT|",
            "2019.3.15f1|15|227|272|144|_DistortionSpeed:212:0:0:1,_Distortion:216:0:0:1|SHADOWS_DEPTH,SHADOWS_SOFT,SPOT|_CUSTOMCOLORS_ON",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|DIRECTIONAL_COOKIE,SHADOWS_SCREEN|_CustomColors,_GLOWREMAPMULTIPLIER_X10",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|DIRECTIONAL_COOKIE,SHADOWS_SCREEN|_CustomColors,_GLOWREMAPMULTIPLIER_X5",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|DIRECTIONAL_COOKIE,SHADOWS_SCREEN|_GLOWREMAPMULTIPLIER_X1",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|DIRECTIONAL_COOKIE|_CustomColors,_GLOWREMAPMULTIPLIER_X10",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|DIRECTIONAL_COOKIE|_CustomColors,_GLOWREMAPMULTIPLIER_X5",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|DIRECTIONAL_COOKIE|_GLOWREMAPMULTIPLIER_X1",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT,SHADOWS_CUBE,SHADOWS_SOFT|_CustomColors,_GLOWREMAPMULTIPLIER_X10",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT,SHADOWS_CUBE,SHADOWS_SOFT|_CustomColors,_GLOWREMAPMULTIPLIER_X5",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT,SHADOWS_CUBE,SHADOWS_SOFT|_GLOWREMAPMULTIPLIER_X1",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT,SHADOWS_CUBE|_CustomColors,_GLOWREMAPMULTIPLIER_X10",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT,SHADOWS_CUBE|_CustomColors,_GLOWREMAPMULTIPLIER_X5",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT,SHADOWS_CUBE|_GLOWREMAPMULTIPLIER_X1",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT_COOKIE,SHADOWS_CUBE,SHADOWS_SOFT|_CustomColors,_GLOWREMAPMULTIPLIER_X10",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT_COOKIE,SHADOWS_CUBE,SHADOWS_SOFT|_CustomColors,_GLOWREMAPMULTIPLIER_X5",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT_COOKIE,SHADOWS_CUBE,SHADOWS_SOFT|_GLOWREMAPMULTIPLIER_X1",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT_COOKIE,SHADOWS_CUBE|_CustomColors,_GLOWREMAPMULTIPLIER_X10",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT_COOKIE,SHADOWS_CUBE|_CustomColors,_GLOWREMAPMULTIPLIER_X5",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT_COOKIE,SHADOWS_CUBE|_GLOWREMAPMULTIPLIER_X1",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT_COOKIE|_CustomColors,_GLOWREMAPMULTIPLIER_X10",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT_COOKIE|_CustomColors,_GLOWREMAPMULTIPLIER_X5",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT_COOKIE|_GLOWREMAPMULTIPLIER_X1",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT|_CustomColors,_GLOWREMAPMULTIPLIER_X10",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT|_CustomColors,_GLOWREMAPMULTIPLIER_X5",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT|_GLOWREMAPMULTIPLIER_X1",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|SHADOWS_DEPTH,SPOT|_CustomColors,_GLOWREMAPMULTIPLIER_X10",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|SHADOWS_DEPTH,SPOT|_CustomColors,_GLOWREMAPMULTIPLIER_X5",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|SHADOWS_DEPTH,SPOT|_GLOWREMAPMULTIPLIER_X1",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|SPOT|_CustomColors,_GLOWREMAPMULTIPLIER_X10",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|SPOT|_CustomColors,_GLOWREMAPMULTIPLIER_X5",
            "2019.3.15f1|15|227|288|32|_texcoord_ST:272:0:0:4|SPOT|_GLOWREMAPMULTIPLIER_X1",
            "2019.3.15f1|15|227|304|64|_texcoord_ST:288:0:0:4|DIRECTIONAL_COOKIE|_COLORGRADIENT_ON,_CUSTOMCOLORS_ON",
            "2019.3.15f1|15|227|304|64|_texcoord_ST:288:0:0:4|POINT_COOKIE|_COLORGRADIENT_ON,_CUSTOMCOLORS_ON",
            "2019.3.15f1|15|227|304|64|_texcoord_ST:288:0:0:4|POINT|_COLORGRADIENT_ON,_CUSTOMCOLORS_ON",
            "2019.3.15f1|15|227|304|64|_texcoord_ST:288:0:0:4|SPOT|_COLORGRADIENT_ON,_CUSTOMCOLORS_ON",
            "2019.3.15f1|15|227|320|112|_texcoord_ST:304:0:0:4|SHADOWS_DEPTH,SHADOWS_SOFT,SPOT,_CUSTOMCOLORS_ON|",
            "2019.3.15f1|15|227|320|112|_texcoord_ST:304:0:0:4|SHADOWS_DEPTH,SHADOWS_SOFT,SPOT|",
            "2019.3.15f1|15|227|368|112|_texcoord_ST:352:0:0:4|SHADOWS_DEPTH,SHADOWS_SOFT,SPOT|_CustomColors,_GLOWREMAPMULTIPLIER_X10",
            "2019.3.15f1|15|227|368|112|_texcoord_ST:352:0:0:4|SHADOWS_DEPTH,SHADOWS_SOFT,SPOT|_CustomColors,_GLOWREMAPMULTIPLIER_X5",
            "2019.3.15f1|15|227|368|112|_texcoord_ST:352:0:0:4|SHADOWS_DEPTH,SHADOWS_SOFT,SPOT|_GLOWREMAPMULTIPLIER_X1",
            "2019.3.15f1|15|33|112|32|_DistortionSpeed:96:0:0:1,_Distortion:100:0:0:1||",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|DIRECTIONAL_COOKIE,SHADOWS_SCREEN|_CustomColors,_GLOWREMAPMULTIPLIER_X10",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|DIRECTIONAL_COOKIE,SHADOWS_SCREEN|_CustomColors,_GLOWREMAPMULTIPLIER_X20",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|DIRECTIONAL_COOKIE,SHADOWS_SCREEN|_CustomColors,_GLOWREMAPMULTIPLIER_X5",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|DIRECTIONAL_COOKIE,SHADOWS_SCREEN|_GLOWREMAPMULTIPLIER_X1",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|DIRECTIONAL_COOKIE|_CustomColors,_GLOWREMAPMULTIPLIER_X10",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|DIRECTIONAL_COOKIE|_CustomColors,_GLOWREMAPMULTIPLIER_X20",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|DIRECTIONAL_COOKIE|_CustomColors,_GLOWREMAPMULTIPLIER_X5",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|DIRECTIONAL_COOKIE|_GLOWREMAPMULTIPLIER_X1",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT,SHADOWS_CUBE,SHADOWS_SOFT|_CustomColors,_GLOWREMAPMULTIPLIER_X10",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT,SHADOWS_CUBE,SHADOWS_SOFT|_CustomColors,_GLOWREMAPMULTIPLIER_X20",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT,SHADOWS_CUBE,SHADOWS_SOFT|_CustomColors,_GLOWREMAPMULTIPLIER_X5",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT,SHADOWS_CUBE,SHADOWS_SOFT|_GLOWREMAPMULTIPLIER_X1",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT,SHADOWS_CUBE|_CustomColors,_GLOWREMAPMULTIPLIER_X10",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT,SHADOWS_CUBE|_CustomColors,_GLOWREMAPMULTIPLIER_X20",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT,SHADOWS_CUBE|_CustomColors,_GLOWREMAPMULTIPLIER_X5",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT,SHADOWS_CUBE|_GLOWREMAPMULTIPLIER_X1",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT_COOKIE,SHADOWS_CUBE,SHADOWS_SOFT|_CustomColors,_GLOWREMAPMULTIPLIER_X10",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT_COOKIE,SHADOWS_CUBE,SHADOWS_SOFT|_CustomColors,_GLOWREMAPMULTIPLIER_X20",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT_COOKIE,SHADOWS_CUBE,SHADOWS_SOFT|_CustomColors,_GLOWREMAPMULTIPLIER_X5",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT_COOKIE,SHADOWS_CUBE,SHADOWS_SOFT|_GLOWREMAPMULTIPLIER_X1",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT_COOKIE,SHADOWS_CUBE|_CustomColors,_GLOWREMAPMULTIPLIER_X10",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT_COOKIE,SHADOWS_CUBE|_CustomColors,_GLOWREMAPMULTIPLIER_X20",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT_COOKIE,SHADOWS_CUBE|_CustomColors,_GLOWREMAPMULTIPLIER_X5",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT_COOKIE,SHADOWS_CUBE|_GLOWREMAPMULTIPLIER_X1",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT_COOKIE|_CustomColors,_GLOWREMAPMULTIPLIER_X10",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT_COOKIE|_CustomColors,_GLOWREMAPMULTIPLIER_X20",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT_COOKIE|_CustomColors,_GLOWREMAPMULTIPLIER_X5",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT_COOKIE|_GLOWREMAPMULTIPLIER_X1",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT|_CustomColors,_GLOWREMAPMULTIPLIER_X10",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT|_CustomColors,_GLOWREMAPMULTIPLIER_X20",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT|_CustomColors,_GLOWREMAPMULTIPLIER_X5",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|POINT|_GLOWREMAPMULTIPLIER_X1",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|SHADOWS_DEPTH,SPOT|_CustomColors,_GLOWREMAPMULTIPLIER_X10",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|SHADOWS_DEPTH,SPOT|_CustomColors,_GLOWREMAPMULTIPLIER_X20",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|SHADOWS_DEPTH,SPOT|_CustomColors,_GLOWREMAPMULTIPLIER_X5",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|SHADOWS_DEPTH,SPOT|_GLOWREMAPMULTIPLIER_X1",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|SPOT|_CustomColors,_GLOWREMAPMULTIPLIER_X10",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|SPOT|_CustomColors,_GLOWREMAPMULTIPLIER_X20",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|SPOT|_CustomColors,_GLOWREMAPMULTIPLIER_X5",
            "2019.3.1f1|15|227|288|32|_texcoord_ST:272:0:0:4|SPOT|_GLOWREMAPMULTIPLIER_X1",
            "2019.3.1f1|15|227|368|112|_texcoord_ST:352:0:0:4|SHADOWS_DEPTH,SHADOWS_SOFT,SPOT|_CustomColors,_GLOWREMAPMULTIPLIER_X10",
            "2019.3.1f1|15|227|368|112|_texcoord_ST:352:0:0:4|SHADOWS_DEPTH,SHADOWS_SOFT,SPOT|_CustomColors,_GLOWREMAPMULTIPLIER_X20",
            "2019.3.1f1|15|227|368|112|_texcoord_ST:352:0:0:4|SHADOWS_DEPTH,SHADOWS_SOFT,SPOT|_CustomColors,_GLOWREMAPMULTIPLIER_X5",
            "2019.3.1f1|15|227|368|112|_texcoord_ST:352:0:0:4|SHADOWS_DEPTH,SHADOWS_SOFT,SPOT|_GLOWREMAPMULTIPLIER_X1",
            "2019.3.2f1|15|227|272|32|_texcoord_ST:256:0:0:4|DIRECTIONAL_COOKIE,SHADOWS_SCREEN|",
            "2019.3.2f1|15|227|272|32|_texcoord_ST:256:0:0:4|DIRECTIONAL_COOKIE,SHADOWS_SCREEN|_CUSTOMCOLORS_ON",
            "2019.3.2f1|15|227|272|32|_texcoord_ST:256:0:0:4|DIRECTIONAL_COOKIE|",
            "2019.3.2f1|15|227|272|32|_texcoord_ST:256:0:0:4|DIRECTIONAL_COOKIE|_CUSTOMCOLORS_ON",
            "2019.3.2f1|15|227|272|32|_texcoord_ST:256:0:0:4|POINT,SHADOWS_CUBE,SHADOWS_SOFT|",
            "2019.3.2f1|15|227|272|32|_texcoord_ST:256:0:0:4|POINT,SHADOWS_CUBE,SHADOWS_SOFT|_CUSTOMCOLORS_ON",
            "2019.3.2f1|15|227|272|32|_texcoord_ST:256:0:0:4|POINT,SHADOWS_CUBE|",
            "2019.3.2f1|15|227|272|32|_texcoord_ST:256:0:0:4|POINT,SHADOWS_CUBE|_CUSTOMCOLORS_ON",
            "2019.3.2f1|15|227|272|32|_texcoord_ST:256:0:0:4|POINT_COOKIE,SHADOWS_CUBE,SHADOWS_SOFT|",
            "2019.3.2f1|15|227|272|32|_texcoord_ST:256:0:0:4|POINT_COOKIE,SHADOWS_CUBE,SHADOWS_SOFT|_CUSTOMCOLORS_ON",
            "2019.3.2f1|15|227|272|32|_texcoord_ST:256:0:0:4|POINT_COOKIE,SHADOWS_CUBE|",
            "2019.3.2f1|15|227|272|32|_texcoord_ST:256:0:0:4|POINT_COOKIE,SHADOWS_CUBE|_CUSTOMCOLORS_ON",
            "2019.3.2f1|15|227|272|32|_texcoord_ST:256:0:0:4|POINT_COOKIE|",
            "2019.3.2f1|15|227|272|32|_texcoord_ST:256:0:0:4|POINT_COOKIE|_CUSTOMCOLORS_ON",
            "2019.3.2f1|15|227|272|32|_texcoord_ST:256:0:0:4|POINT|",
            "2019.3.2f1|15|227|272|32|_texcoord_ST:256:0:0:4|POINT|_CUSTOMCOLORS_ON",
            "2019.3.2f1|15|227|272|32|_texcoord_ST:256:0:0:4|SHADOWS_DEPTH,SPOT|",
            "2019.3.2f1|15|227|272|32|_texcoord_ST:256:0:0:4|SHADOWS_DEPTH,SPOT|_CUSTOMCOLORS_ON",
            "2019.3.2f1|15|227|272|32|_texcoord_ST:256:0:0:4|SPOT|",
            "2019.3.2f1|15|227|272|32|_texcoord_ST:256:0:0:4|SPOT|_CUSTOMCOLORS_ON",
            "2019.3.2f1|15|227|352|112|_texcoord_ST:336:0:0:4|SHADOWS_DEPTH,SHADOWS_SOFT,SPOT|",
            "2019.3.2f1|15|227|352|112|_texcoord_ST:336:0:0:4|SHADOWS_DEPTH,SHADOWS_SOFT,SPOT|_CUSTOMCOLORS_ON",
        };

        internal static RuntimeNativeBufferMember CreateIfPresent(AssetTypeValueField buffer, AssetTypeValueField record,
            int stage, bool stereo, bool cubemap, string version, AssetTypeValueField pass, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties)
        {
            if (stage != 1 || cubemap || name(Number(buffer, "m_NameIndex")) != "$Globals"
                || Number(record, "m_ShaderHardwareTier") != 3 || Field(pass, "m_HasInstancingVariant").AsBool
                || ShaderSerializationSchema.ProceduralInstancing(pass)) return null;
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second")).ToArray();
            if (modes.Length != 1 || !modes[0].Equals("ForwardAdd", StringComparison.OrdinalIgnoreCase)) return null;
            var matrices = Items(buffer, "m_MatrixParams"); var vectors = Items(buffer, "m_VectorParams");
            if (matrices.Count != 1 || Items(buffer, "m_StructParams").Count != 0) return null;
            var matrix = matrices[0]; int bytes = (int)Number(buffer, "m_Size"), offset = (int)Number(matrix, "m_Index");
            if (name(Number(matrix, "m_NameIndex")) != "unity_WorldToLight" || Number(matrix, "m_Type") != 0
                || Number(matrix, "m_ArraySize") != 0 || Number(matrix, "m_RowCount") != 4
                || properties.ContainsKey("unity_WorldToLight")) return null;
            bool combined = !record["m_KeywordIndices"].IsDummy;
            bool split = !record["m_GlobalKeywordIndices"].IsDummy;
            RequireValid(combined ? !split && record["m_LocalKeywordIndices"].IsDummy
                : split && !record["m_LocalKeywordIndices"].IsDummy,
                "Authored ForwardAdd matrix keyword representation is incomplete or ambiguous");
            if (combined) return null;
            var global = Items(record, "m_GlobalKeywordIndices").Select(k => name(Number(k))).ToArray();
            var local = Items(record, "m_LocalKeywordIndices").Select(k => name(Number(k))).ToArray();
            if (global.Distinct(StringComparer.Ordinal).Count() != global.Length || local.Distinct(StringComparer.Ordinal).Count() != local.Length
                || global.Contains("UNITY_SINGLE_PASS_STEREO") != stereo || local.Contains("UNITY_SINGLE_PASS_STEREO")) return null;
            string packing = string.Join(",", vectors.Select(v => string.Join(":", name(Number(v, "m_NameIndex")),
                Number(v, "m_Index"), Number(v, "m_Type"), Number(v, "m_ArraySize"), Number(v, "m_Dim"))));
            string key = string.Join("|", version, Number(record, "m_GpuProgramType"), Number(record, "m_ShaderRequirements"),
                bytes, offset, packing, string.Join(",", global.Where(k => k != "UNITY_SINGLE_PASS_STEREO").OrderBy(k => k, StringComparer.Ordinal)),
                string.Join(",", local.OrderBy(k => k, StringComparer.Ordinal)));
            if (!Contracts.Contains(key)) return null;
            Require(Items(record, "m_TextureParams").Count == 0 && Items(record, "m_Samplers").Count == 0,
                "Authored ForwardAdd matrix vertex resources are unsupported");
            RequireValid(bytes > 0 && bytes <= 65536 && bytes % 16 == 0 && offset >= 0 && offset % 16 == 0 && offset + 64 <= bytes,
                "Authored ForwardAdd native matrix exceeds its source group");
            foreach (var vector in vectors)
            {
                string semantic = name(Number(vector, "m_NameIndex")); long position = Number(vector, "m_Index");
                bool transform = semantic.EndsWith("_ST", StringComparison.Ordinal);
                string propertyName = transform ? semantic.Substring(0, semantic.Length - 3) : semantic;
                Require(properties.TryGetValue(propertyName, out var property) && (transform
                    ? Number(property, "m_Type") == 4 && !properties.ContainsKey(semantic)
                    : Number(property, "m_Type") == 2 || Number(property, "m_Type") == 3),
                    "Authored ForwardAdd field has no original material owner: " + semantic);
                RequireValid(position >= offset + 64 || position + Number(vector, "m_Dim") * 4 <= offset,
                    "Authored ForwardAdd matrix/material fields overlap");
            }
            return new RuntimeNativeBufferMember(new RuntimeBufferParameter("unity_WorldToLight", offset, 4, matrixRows: 4), false,
                "UNFULFILLED exact original Unity " + version + " ForwardAdd per-light/per-renderer/per-camera/per-draw Float32 unity_WorldToLight at $Globals byte"
                + offset + " in its unchanged " + bytes + "-byte mixed group. Preserve all16 original coefficients, stored row convention, selected-light projection/cookie/attenuation, source-eye correspondence, lifetime and native/material/renderer override precedence. Keep all authored field values, offsets, unused words and original matrix instructions. No reconstruction, transpose, identity/default matrix, replacement constant buffer, native producer or runtime admission is supplied.");
        }

        internal static ShaderRuntimeRequirement Requirement(RuntimeNativeBufferMember member, int subshader, int pass)
            => new ShaderRuntimeRequirement("OriginalAuthoredForwardAddWorldToLight", member.Parameter.Semantic,
                member.RequiredValue + " Preserve the original additive draw order, selectors, blend/depth state and renderer/light/camera association. Offline conversion does not fulfill native lighting delivery, original draw scheduling or rendering parity.", subshader, pass);
    }
}
